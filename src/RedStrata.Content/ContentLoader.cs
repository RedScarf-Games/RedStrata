using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;
using RedStrata.Content.Packs;

namespace RedStrata.Content;

/// <summary>
/// Loads one content kind from a <see cref="PackSet"/>. Files live at <c>data/&lt;kind&gt;/&lt;ns&gt;/&lt;path&gt;.json</c>.
/// Later packs override earlier ones by key. A top-level <c>"parent"</c> string names another key of the same kind;
/// the child is deep-merged over the parent (depth at most 64, cycles rejected).
/// </summary>
public static class ContentLoader
{
    private const string Prefix = "data/";
    private const string Suffix = ".json";

    /// <summary>
    /// Decodes every key of <typeparamref name="T"/>'s kind. Values are returned in key order. When
    /// <paramref name="registry"/> is non-null each value is also registered in key order, giving deterministic ids.
    /// </summary>
    public static IReadOnlyDictionary<ResourceKey, T> Load<T>(PackSet packs, IContentDecoder<T> decoder,
        Registry<T>? registry, ContentDiagnostics diag) where T : class
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(diag);

        string kindPrefix = Prefix + decoder.Kind + "/";
        var files = new SortedDictionary<ResourceKey, FileRef>();
        foreach (ContentPack pack in packs.Packs)
        {
            foreach (string file in pack.Source.ListFiles())
            {
                if (!file.StartsWith(kindPrefix, StringComparison.Ordinal) || !file.EndsWith(Suffix, StringComparison.Ordinal)) continue;
                string rest = file.Substring(kindPrefix.Length, file.Length - kindPrefix.Length - Suffix.Length);
                int slash = rest.IndexOf('/');
                if (slash <= 0 || !ResourceKey.TryParse(rest.Substring(0, slash) + ":" + rest.Substring(slash + 1), out ResourceKey key))
                {
                    diag.Add(DiagnosticSeverity.Error, file, "", "file path does not map to a valid resource key");
                    continue;
                }
                files[key] = new FileRef(pack, file);
            }
        }

        var resolved = new SortedDictionary<ResourceKey, T>();
        var stack = new List<ResourceKey>();
        foreach (KeyValuePair<ResourceKey, FileRef> entry in files)
        {
            diag.CurrentFile = entry.Value.Path;
            using JsonDocument? doc = LoadDocument(entry.Key, files, diag, stack, 0);
            if (doc is null) continue;
            T? value = decoder.Decode(entry.Key, doc.RootElement, diag);
            if (value is not null) resolved[entry.Key] = value;
        }

        if (registry is not null)
        {
            foreach (KeyValuePair<ResourceKey, T> kv in resolved)
            {
                if (!registry.TryRegister(kv.Key, kv.Value, out _))
                    diag.Add(DiagnosticSeverity.Error, "", "", "could not register '" + kv.Key + "'");
            }
        }
        return resolved;
    }

    private static JsonDocument? LoadDocument(ResourceKey key, SortedDictionary<ResourceKey, FileRef> files,
        ContentDiagnostics diag, List<ResourceKey> stack, int depth)
    {
        if (!files.TryGetValue(key, out FileRef file))
        {
            diag.Error("parent", "unknown key '" + key + "'");
            return null;
        }
        if (depth > JsonReadOptions.MaxDepth)
        {
            diag.Error("parent", "inheritance chain too deep");
            return null;
        }
        if (stack.Contains(key))
        {
            diag.Error("parent", "inheritance cycle at '" + key + "'");
            return null;
        }
        if (file.Pack.Source.Length(file.Path) > JsonReadOptions.MaxFileBytes)
        {
            diag.Add(DiagnosticSeverity.Error, file.Path, "", "file exceeds 4 MiB");
            return null;
        }

        JsonDocument child;
        try
        {
            child = JsonDocument.Parse(file.Pack.Source.ReadFile(file.Path), JsonReadOptions.Document);
        }
        catch (JsonException ex)
        {
            diag.Add(DiagnosticSeverity.Error, file.Path, "", "malformed JSON: " + ex.Message);
            return null;
        }

        JsonElement root = child.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("parent", out JsonElement parentEl))
            return child;

        if (parentEl.ValueKind != JsonValueKind.String || !ResourceKey.TryParse(parentEl.GetString(), out ResourceKey parentKey))
        {
            diag.Error("parent", "must be a resource key string");
            child.Dispose();
            return null;
        }

        stack.Add(key);
        JsonDocument? parentDoc = LoadDocument(parentKey, files, diag, stack, depth + 1);
        stack.RemoveAt(stack.Count - 1);
        if (parentDoc is null)
        {
            child.Dispose();
            return null;
        }
        if (parentDoc.RootElement.ValueKind != JsonValueKind.Object)
        {
            diag.Error("parent", "parent '" + parentKey + "' is not an object");
            child.Dispose();
            parentDoc.Dispose();
            return null;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsonMerge.WriteObject(writer, root, parentDoc.RootElement, true);
        }
        child.Dispose();
        parentDoc.Dispose();
        return JsonDocument.Parse(buffer.WrittenMemory, JsonReadOptions.Document);
    }

    private readonly record struct FileRef(ContentPack Pack, string Path);
}
