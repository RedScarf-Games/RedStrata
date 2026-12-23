using System;
using System.Collections.Generic;
using RedStrata.Core.Serialization;

namespace RedStrata.Content;

/// <summary>Result of merging a persisted id map with the current content keys.</summary>
/// <param name="Map">The merged map. Persisted ids are kept, new keys are appended.</param>
/// <param name="Added">Keys that received new ids.</param>
/// <param name="Missing">Persisted keys absent from current content. They keep their ids, so the ids are never reused.</param>
public sealed record IdMergeResult(IdMap Map, IReadOnlyList<ResourceKey> Added, IReadOnlyList<ResourceKey> Missing);

/// <summary>
/// Persistent mapping from <see cref="ResourceKey"/> to dense integer ids. Ids survive content changes:
/// once assigned they are kept, removed keys keep their id reserved, and new keys get the next id
/// (a high-water mark that never decreases). Serialized as a versioned, CRC-protected blob.
/// Not thread-safe.
/// </summary>
public sealed class IdMap
{
    /// <summary>Format version written to and accepted from the header.</summary>
    public const ushort FormatVersion = 1;

    /// <summary>Upper bound on entries accepted from serialized data.</summary>
    public const int MaxEntries = 1 << 20;

    /// <summary>Upper bound on the payload size accepted from serialized data.</summary>
    public const int MaxPayloadBytes = 64 << 20;

    private static readonly byte[] Magic = { (byte)'R', (byte)'S', (byte)'I', (byte)'M' };

    private readonly Dictionary<ResourceKey, int> _ids = new();
    private readonly Dictionary<int, ResourceKey> _keys = new();
    private int _nextId;

    /// <summary>Number of mapped keys (including reserved keys from earlier content).</summary>
    public int Count => _ids.Count;

    /// <summary>High-water mark: the id the next new key will receive. Ids below it are never reused.</summary>
    public int NextId => _nextId;

    /// <summary>Returns the id for <paramref name="key"/>, if mapped.</summary>
    public bool TryGetId(ResourceKey key, out int id) => _ids.TryGetValue(key, out id);

    /// <summary>Returns the key bound to <paramref name="id"/>, if any.</summary>
    public bool TryGetKey(int id, out ResourceKey key) => _keys.TryGetValue(id, out key);

    /// <summary>Returns the id for <paramref name="key"/>, assigning the next id when the key is new.</summary>
    public int GetOrAssign(ResourceKey key)
    {
        if (_ids.TryGetValue(key, out int existing)) return existing;
        if (_nextId == int.MaxValue) throw new InvalidOperationException("Id space exhausted.");
        int id = _nextId++;
        _ids.Add(key, id);
        _keys.Add(id, key);
        return id;
    }

    /// <summary>Returns the keys in ascending ordinal order.</summary>
    public List<ResourceKey> SortedKeys()
    {
        var list = new List<ResourceKey>(_ids.Keys);
        list.Sort();
        return list;
    }

    /// <summary>Merges persisted ids with the keys of current content. Existing ids are kept; new keys are appended.</summary>
    /// <param name="persisted">Map loaded from the last save (may be empty).</param>
    /// <param name="current">Keys present in the current content.</param>
    public static IdMergeResult Merge(IdMap persisted, IEnumerable<ResourceKey> current)
    {
        ArgumentNullException.ThrowIfNull(persisted);
        ArgumentNullException.ThrowIfNull(current);
        var merged = new IdMap();
        foreach (ResourceKey key in persisted.SortedKeys())
        {
            persisted.TryGetId(key, out int id);
            merged.Bind(key, id);
        }
        merged._nextId = persisted._nextId;

        var seen = new HashSet<ResourceKey>();
        var added = new List<ResourceKey>();
        foreach (ResourceKey key in current)
        {
            if (!seen.Add(key)) continue;
            if (merged._ids.ContainsKey(key)) continue;
            merged.GetOrAssign(key);
            added.Add(key);
        }

        var missing = new List<ResourceKey>();
        foreach (ResourceKey key in persisted.SortedKeys())
        {
            if (!seen.Contains(key)) missing.Add(key);
        }
        added.Sort();
        return new IdMergeResult(merged, added, missing);
    }

    /// <summary>
    /// Builds a remap table from ids in <paramref name="from"/> to ids in <paramref name="to"/>.
    /// Entry i is the new id of old id i, or -1 when the key is absent from <paramref name="to"/>.
    /// </summary>
    public static int[] BuildRemap(IdMap from, IdMap to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var table = new int[from._nextId];
        Array.Fill(table, -1);
        foreach (KeyValuePair<int, ResourceKey> pair in from._keys)
        {
            if (to._ids.TryGetValue(pair.Value, out int newId)) table[pair.Key] = newId;
        }
        return table;
    }

    /// <summary>XxHash64 over the sorted (key, id) pairs. Equal maps give equal hashes on every platform.</summary>
    public ulong ContentHash()
    {
        using var writer = new ByteWriter(64 + _ids.Count * 24);
        foreach (ResourceKey key in SortedKeys())
        {
            writer.WriteString(key.Value);
            writer.WriteU32((uint)_ids[key]);
        }
        return XxHash64.Compute(writer.WrittenSpan);
    }

    /// <summary>Serializes the map. Layout: magic "RSIM", u16 version, u32 payload length, payload, u32 CRC32C of payload.</summary>
    public byte[] Serialize()
    {
        using var payload = new ByteWriter(64 + _ids.Count * 24);
        payload.WriteVarU32((uint)_nextId);
        payload.WriteVarU32((uint)_ids.Count);
        foreach (ResourceKey key in SortedKeys())
        {
            payload.WriteString(key.Value);
            payload.WriteVarU32((uint)_ids[key]);
        }

        using var output = new ByteWriter(payload.WrittenSpan.Length + 16);
        output.WriteBytes(Magic);
        output.WriteU16(FormatVersion);
        output.WriteU32((uint)payload.WrittenSpan.Length);
        output.WriteBytes(payload.WrittenSpan);
        output.WriteU32(Crc32C.Compute(payload.WrittenSpan));
        return output.ToArray();
    }

    /// <summary>Parses a serialized map. Rejects bad magic, versions, sizes, CRC, duplicate or invalid entries.</summary>
    /// <exception cref="WireFormatException">The data is corrupt or unsupported.</exception>
    public static IdMap Deserialize(ReadOnlySpan<byte> data)
    {
        var reader = new ByteReader(data);
        ReadOnlySpan<byte> magic = reader.ReadBytes(Magic.Length);
        if (!magic.SequenceEqual(Magic)) throw new WireFormatException("Bad id map magic.");
        ushort version = reader.ReadU16();
        if (version != FormatVersion) throw new WireFormatException($"Unsupported id map version {version}.");
        uint payloadRaw = reader.ReadU32();
        if (reader.Remaining < 4 || payloadRaw > MaxPayloadBytes || payloadRaw > (uint)(reader.Remaining - 4))
            throw new WireFormatException("Id map payload length out of range.");
        ReadOnlySpan<byte> payload = reader.ReadBytes((int)payloadRaw);
        uint crc = reader.ReadU32();
        reader.ExpectEnd();
        if (Crc32C.Compute(payload) != crc) throw new WireFormatException("Id map CRC mismatch.");

        var body = new ByteReader(payload);
        var map = new IdMap();
        uint next = body.ReadVarU32();
        // Ids are dense and never removed, so the high-water mark cannot exceed the entry limit; bounding it caps BuildRemap allocation.
        if (next > MaxEntries) throw new WireFormatException("Id map high-water mark out of range.");
        int count = body.ReadCount(MaxEntries);
        var usedIds = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            string text = body.ReadString(ResourceKey.MaxLength);
            if (!ResourceKey.TryParse(text, out ResourceKey key))
                throw new WireFormatException("Invalid resource key in id map.");
            uint id = body.ReadVarU32();
            if (id >= next) throw new WireFormatException("Id above high-water mark.");
            if (!usedIds.Add((int)id)) throw new WireFormatException("Duplicate id in id map.");
            if (map._ids.ContainsKey(key)) throw new WireFormatException("Duplicate key in id map.");
            map.Bind(key, (int)id);
        }
        body.ExpectEnd();
        map._nextId = (int)next;
        return map;
    }

    private void Bind(ResourceKey key, int id)
    {
        _ids.Add(key, id);
        _keys.Add(id, key);
        if (id >= _nextId) _nextId = id + 1;
    }
}
