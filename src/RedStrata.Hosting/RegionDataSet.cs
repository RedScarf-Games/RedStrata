using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Hosting;

/// <summary>
/// The <see cref="IRegionData"/> of a world and the section that stores them: varu32 count (1 to 1024), then for each, sorted by
/// key, the key, u16 version, varu32 length and the bytes. Owner thread only.
/// </summary>
internal sealed class RegionDataSet
{
    public const ushort SectionVersion = 1;
    public const int MaxKinds = 1024;
    public const int MaxKeyLength = 64;
    public const int MaxBytes = 16 * 1024 * 1024;

    private readonly record struct Entry(string Key, ushort Version, byte[] Bytes);

    /// <summary>The settings as they were at the start. The game's object could give other ones later.</summary>
    private sealed record Kind(string Key, ushort Version, int MaxBytes, IRegionData Data);

    private readonly SortedDictionary<string, Kind> _kinds = new(StringComparer.Ordinal);

    /// <summary>Data of regions in memory whose key nobody registered. It is written back as it is.</summary>
    private readonly Dictionary<RegionPos, List<Entry>> _unknown = new();
    private readonly ByteWriter _writer = new(256);

    public RegionDataSet(IReadOnlyList<IRegionData> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        if (kinds.Count > MaxKinds) throw new ArgumentException("At most " + MaxKinds + " kinds of region data are allowed.", nameof(kinds));
        foreach (IRegionData data in kinds)
        {
            ArgumentNullException.ThrowIfNull(data, nameof(kinds));
            var kind = new Kind(data.Key, data.Version, data.MaxBytes, data);
            if (!IsKey(kind.Key)) throw new ArgumentException("The key of region data must have 1 to 64 visible ASCII characters: " + kind.Key, nameof(kinds));
            if (kind.MaxBytes is < 1 or > MaxBytes) throw new ArgumentException("Region data " + kind.Key + " must allow 1 to " + MaxBytes + " bytes.", nameof(kinds));
            if (!_kinds.TryAdd(kind.Key, kind)) throw new ArgumentException("Region data " + kind.Key + " is registered twice.", nameof(kinds));
        }
    }

    /// <summary>The section for a region, or null when it has no data. Calls the game, so it may throw anything.</summary>
    public byte[]? Write(RegionPos region)
    {
        _unknown.TryGetValue(region, out List<Entry>? unknown);
        if (_kinds.Count == 0 && unknown is null) return null;
        List<Entry> entries = unknown is null ? new() : new(unknown);
        foreach (Kind kind in _kinds.Values)
        {
            _writer.Reset();
            if (!kind.Data.Write(region, _writer)) continue;
            int length = _writer.WrittenSpan.Length;
            if (length > kind.MaxBytes)
            {
                throw new InvalidOperationException("Region data " + kind.Key + " takes " + length + " bytes; its limit is " + kind.MaxBytes + ".");
            }

            entries.Add(new Entry(kind.Key, kind.Version, _writer.ToArray()));
        }

        if (entries.Count == 0) return null;
        if (entries.Count > MaxKinds) throw new InvalidOperationException("The region has data of " + entries.Count + " kinds; the limit is " + MaxKinds + ".");
        entries.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        using var w = new ByteWriter(256);
        w.WriteVarU32((uint)entries.Count);
        foreach (Entry entry in entries)
        {
            w.WriteString(entry.Key);
            w.WriteU16(entry.Version);
            w.WriteBlob(entry.Bytes);
        }

        return w.ToArray();
    }

    /// <summary>Hands the data of a section to the game and keeps the rest.</summary>
    /// <param name="region">Region the section is from.</param>
    /// <param name="section">The section.</param>
    /// <param name="handedOut">Set before the game gets anything. Until then an error leaves no trace.</param>
    public void Read(RegionPos region, ReadOnlySpan<byte> section, ref bool handedOut)
    {
        // All of it is checked before the game sees a part.
        var known = new List<(Kind Kind, ushort Version, int Start, int Length)>();
        List<Entry>? unknown = null;
        var r = new ByteReader(section);
        int count = r.ReadCount(MaxKinds);
        if (count == 0) throw new WireFormatException("The section of region data is empty.");
        string previous = "";
        for (int i = 0; i < count; i++)
        {
            string key = r.ReadString(MaxKeyLength);
            if (!IsKey(key) || string.CompareOrdinal(key, previous) <= 0) throw new WireFormatException("Keys of region data are invalid or not sorted.");
            previous = key;
            ushort version = r.ReadU16();
            ReadOnlySpan<byte> bytes = r.ReadBlob(MaxBytes);
            if (!_kinds.TryGetValue(key, out Kind? kind))
            {
                (unknown ??= new()).Add(new Entry(key, version, bytes.ToArray()));
                continue;
            }

            if (version > kind.Version) throw new WireFormatException("Region data " + key + " has version " + version + ", newer than " + kind.Version + ".");
            if (bytes.Length > kind.MaxBytes) throw new WireFormatException("Region data " + key + " takes " + bytes.Length + " bytes; its limit is " + kind.MaxBytes + ".");
            known.Add((kind, version, r.Position - bytes.Length, bytes.Length));
        }

        r.ExpectEnd();
        foreach ((Kind kind, ushort version, int start, int length) in known)
        {
            handedOut = true;
            kind.Data.Read(region, version, section.Slice(start, length));
        }

        if (unknown is not null) _unknown[region] = unknown;
    }

    public void Attach(HostedWorld world)
    {
        foreach (Kind kind in _kinds.Values) kind.Data.Attach(world);
    }

    public void Forget(RegionPos region)
    {
        _unknown.Remove(region);
        foreach (Kind kind in _kinds.Values) kind.Data.Unload(region);
    }

    private static bool IsKey(string? key)
    {
        if (key is null || key.Length is < 1 or > MaxKeyLength) return false;
        foreach (char c in key)
        {
            if (c is <= ' ' or > '~') return false;
        }

        return true;
    }
}
