using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using RedStrata.Core.IO;

namespace RedStrata.Content.Packs;

/// <summary>A parsed <c>pack.json</c> manifest plus the file source it describes.</summary>
public sealed class ContentPack
{
    /// <summary>Maximum number of declared dependencies.</summary>
    public const int MaxDependencies = 64;

    /// <summary>Priority range limit (inclusive).</summary>
    public const int MaxPriority = 1000;

    /// <summary>Maximum pack id length.</summary>
    public const int MaxIdLength = 64;

    /// <summary>Pack manifest file name.</summary>
    public const string ManifestFile = "pack.json";

    /// <summary>Creates a pack from already validated parts.</summary>
    public ContentPack(string id, string version, IReadOnlyList<string> dependsOn, int priority, IPackSource source)
    {
        Id = id;
        Version = version;
        DependsOn = dependsOn;
        Priority = priority;
        Source = source;
    }

    /// <summary>Pack id.</summary>
    public string Id { get; }

    /// <summary>Pack version string.</summary>
    public string Version { get; }

    /// <summary>Ids of packs that must load first.</summary>
    public IReadOnlyList<string> DependsOn { get; }

    /// <summary>Load priority; lower loads first among ready packs.</summary>
    public int Priority { get; }

    /// <summary>File source for the pack contents.</summary>
    public IPackSource Source { get; }

    /// <summary>Returns true when <paramref name="id"/> is a legal pack id.</summary>
    public static bool IsValidId(string id)
    {
        if (id.Length == 0 || id.Length > MaxIdLength) return false;
        foreach (char c in id)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// Parses and validates <c>pack.json</c> from a pack source.
    /// Returns null and adds an error to <paramref name="diag"/> when the manifest is unusable.
    /// </summary>
    public static ContentPack? Read(IPackSource source, ContentDiagnostics diag)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(diag);
        diag.CurrentFile = ManifestFile;
        if (!source.Exists(ManifestFile))
        {
            diag.Error("", "missing pack.json");
            return null;
        }
        if (source.Length(ManifestFile) > JsonReadOptions.MaxFileBytes)
        {
            diag.Error("", "pack.json too large");
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(source.ReadFile(ManifestFile), JsonReadOptions.Document);
            return FromJson(doc.RootElement, source, diag);
        }
        catch (JsonException ex)
        {
            diag.Error("", "malformed JSON: " + ex.Message);
            return null;
        }
    }

    private static ContentPack? FromJson(JsonElement root, IPackSource source, ContentDiagnostics diag)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            diag.Error("", "pack.json must be an object");
            return null;
        }
        if (!root.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String)
        {
            diag.Error("id", "required string");
            return null;
        }
        string id = idEl.GetString()!;
        if (!IsValidId(id))
        {
            diag.Error("id", "invalid pack id");
            return null;
        }
        string version = "0";
        if (root.TryGetProperty("version", out JsonElement verEl))
        {
            if (verEl.ValueKind != JsonValueKind.String || verEl.GetString()!.Length > 64)
            {
                diag.Error("version", "must be a string of at most 64 characters");
                return null;
            }
            version = verEl.GetString()!;
        }
        var deps = new List<string>();
        if (root.TryGetProperty("dependsOn", out JsonElement depEl))
        {
            if (depEl.ValueKind != JsonValueKind.Array || depEl.GetArrayLength() > MaxDependencies)
            {
                diag.Error("dependsOn", "must be an array of at most 64 pack ids");
                return null;
            }
            foreach (JsonElement d in depEl.EnumerateArray())
            {
                if (d.ValueKind != JsonValueKind.String || !IsValidId(d.GetString()!))
                {
                    diag.Error("dependsOn", "entries must be valid pack ids");
                    return null;
                }
                deps.Add(d.GetString()!);
            }
        }
        int priority = 0;
        if (root.TryGetProperty("priority", out JsonElement prEl))
        {
            if (prEl.ValueKind != JsonValueKind.Number || !prEl.TryGetInt32(out priority)
                || priority < -MaxPriority || priority > MaxPriority)
            {
                diag.Error("priority", "must be an integer in [-1000, 1000]");
                return null;
            }
        }
        return new ContentPack(id, version, deps, priority, source);
    }
}
