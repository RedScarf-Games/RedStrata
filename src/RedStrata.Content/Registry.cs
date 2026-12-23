using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace RedStrata.Content;

/// <summary>
/// Registry of content values keyed by <see cref="ResourceKey"/>. Values are registered while loading,
/// then <see cref="Freeze"/> resolves tags. Ids are dense and assigned in registration order, so a
/// deterministic load order gives deterministic ids. Not thread-safe; instances are not static.
/// </summary>
/// <typeparam name="T">Value type stored per entry.</typeparam>
public sealed class Registry<T> where T : notnull
{
    /// <summary>Maximum nesting depth of tag-in-tag references.</summary>
    public const int MaxTagDepth = 32;

    /// <summary>One registered entry.</summary>
    /// <param name="Id">Dense id.</param>
    /// <param name="Key">Resource key.</param>
    /// <param name="Value">Stored value.</param>
    public readonly record struct Entry(int Id, ResourceKey Key, T Value);

    private readonly List<Entry> _entries = new();
    private readonly Dictionary<ResourceKey, int> _index = new();
    private readonly Dictionary<ResourceKey, List<string>> _pendingTags = new();
    private readonly Dictionary<ResourceKey, int[]> _resolvedTags = new();

    /// <summary>Name used in diagnostics.</summary>
    public string Name { get; }

    /// <summary>Creates an empty registry.</summary>
    public Registry(string name = "")
    {
        Name = name ?? string.Empty;
    }

    /// <summary>Number of registered entries.</summary>
    public int Count => _entries.Count;

    /// <summary>True after <see cref="Freeze"/>.</summary>
    public bool IsFrozen { get; private set; }

    /// <summary>Registers a value; throws on duplicate keys or after freezing.</summary>
    public int Register(ResourceKey key, T value)
    {
        if (!TryRegister(key, value, out int id))
        {
            throw new InvalidOperationException(IsFrozen
                ? "Registry '" + Name + "' is frozen; cannot register '" + key.Value + "'."
                : "Duplicate key '" + key.Value + "' in registry '" + Name + "'.");
        }
        return id;
    }

    /// <summary>Registers a value. Returns false on duplicate keys or after freezing.</summary>
    public bool TryRegister(ResourceKey key, T value, out int id)
    {
        id = -1;
        if (IsFrozen || !key.IsValid || value is null || _index.ContainsKey(key))
        {
            return false;
        }
        id = _entries.Count;
        _entries.Add(new Entry(id, key, value));
        _index.Add(key, id);
        return true;
    }

    /// <summary>
    /// Adds a member to a tag. A member is either an entry key (<c>ns:path</c>) or another tag written
    /// as <c>#ns:tag</c>. Only valid before <see cref="Freeze"/>.
    /// </summary>
    public void AddTagMember(ResourceKey tag, string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (IsFrozen)
        {
            throw new InvalidOperationException("Registry '" + Name + "' is frozen; cannot add tag members.");
        }
        if (!_pendingTags.TryGetValue(tag, out List<string>? list))
        {
            list = new List<string>();
            _pendingTags.Add(tag, list);
        }
        list.Add(member);
    }

    /// <summary>
    /// Resolves all tags to sorted id sets. Unknown members, unknown tags and tag cycles are reported to
    /// <paramref name="diag"/>; without a sink, the first problem throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public void Freeze(ContentDiagnostics? diag = null)
    {
        if (IsFrozen)
        {
            return;
        }
        var sink = diag ?? new ContentDiagnostics();
        int errorsBefore = sink.ErrorCount;
        var state = new Dictionary<ResourceKey, byte>();
        var keys = new List<ResourceKey>(_pendingTags.Keys);
        keys.Sort();
        foreach (ResourceKey tag in keys)
        {
            ResolveTag(tag, 0, state, sink);
        }
        IsFrozen = true;
        if (diag is null && sink.ErrorCount > errorsBefore)
        {
            throw new InvalidOperationException("Registry '" + Name + "' failed to freeze: " + sink.Items[0].Message);
        }
    }

    private int[] ResolveTag(ResourceKey tag, int depth, Dictionary<ResourceKey, byte> state, ContentDiagnostics sink)
    {
        if (_resolvedTags.TryGetValue(tag, out int[]? done))
        {
            return done;
        }
        if (state.TryGetValue(tag, out byte s) && s == 1)
        {
            sink.Add(DiagnosticSeverity.Error, string.Empty, string.Empty, "Tag cycle through '#" + tag.Value + "' in registry '" + Name + "'.");
            return Array.Empty<int>();
        }
        if (depth > MaxTagDepth)
        {
            sink.Add(DiagnosticSeverity.Error, string.Empty, string.Empty, "Tag nesting too deep at '#" + tag.Value + "'.");
            return Array.Empty<int>();
        }
        state[tag] = 1;
        var ids = new SortedSet<int>();
        foreach (string member in _pendingTags[tag])
        {
            if (member.StartsWith('#'))
            {
                if (!ResourceKey.TryParse(member.Substring(1), out ResourceKey sub) || !_pendingTags.ContainsKey(sub))
                {
                    sink.Add(DiagnosticSeverity.Error, string.Empty, string.Empty, "Unknown tag '" + member + "' in '#" + tag.Value + "'.");
                    continue;
                }
                foreach (int id in ResolveTag(sub, depth + 1, state, sink))
                {
                    ids.Add(id);
                }
            }
            else if (!ResourceKey.TryParse(member, out ResourceKey entry) || !_index.TryGetValue(entry, out int id))
            {
                sink.Add(DiagnosticSeverity.Error, string.Empty, string.Empty, "Unknown member '" + member + "' in '#" + tag.Value + "'.");
            }
            else
            {
                ids.Add(id);
            }
        }
        state[tag] = 2;
        var result = new int[ids.Count];
        ids.CopyTo(result);
        _resolvedTags[tag] = result;
        return result;
    }

    /// <summary>Attempts to get a value by key.</summary>
    public bool TryGetValue(ResourceKey key, [MaybeNullWhen(false)] out T value)
    {
        if (_index.TryGetValue(key, out int id))
        {
            value = _entries[id].Value;
            return true;
        }
        value = default;
        return false;
    }

    /// <summary>Attempts to get the dense id of a key.</summary>
    public bool TryGetId(ResourceKey key, out int id) => _index.TryGetValue(key, out id);

    /// <summary>Gets the value with a dense id.</summary>
    public T this[int id] => _entries[id].Value;

    /// <summary>Gets the key with a dense id.</summary>
    public ResourceKey KeyOf(int id) => _entries[id].Key;

    /// <summary>Gets the sorted ids of a frozen tag. Throws if the registry is not frozen.</summary>
    public bool TryGetTag(ResourceKey tag, out ReadOnlyMemory<int> ids)
    {
        if (!IsFrozen)
        {
            throw new InvalidOperationException("Registry '" + Name + "' must be frozen before tags can be read.");
        }
        if (_resolvedTags.TryGetValue(tag, out int[]? arr))
        {
            ids = arr;
            return true;
        }
        ids = ReadOnlyMemory<int>.Empty;
        return false;
    }

    /// <summary>Enumerates entries in id order.</summary>
    public IEnumerable<Entry> Entries()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            yield return _entries[i];
        }
    }
}
