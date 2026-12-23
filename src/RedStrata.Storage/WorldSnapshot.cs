using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.Storage;

/// <summary>
/// A partial set of changes to commit: region and global payloads to set or retire, plus optional header and schema updates.
/// Payloads are copied on entry. Snapshots are not thread-safe; build them on one thread.
/// </summary>
public sealed class WorldSnapshot
{
    /// <summary>Upper bound for one region payload.</summary>
    public const int MaxRegionBytes = 64 * 1024 * 1024;

    internal readonly Dictionary<long, byte[]> RegionSets = new();
    internal readonly HashSet<long> RegionRetires = new();
    internal readonly Dictionary<string, byte[]> GlobalSets = new(StringComparer.Ordinal);
    internal readonly HashSet<string> GlobalRetires = new(StringComparer.Ordinal);
    internal readonly Dictionary<ushort, ushort> SchemaSets = new();
    internal byte[]? Header;
    internal ushort Format;

    /// <summary>True when the snapshot changes nothing.</summary>
    public bool IsEmpty =>
        RegionSets.Count == 0 && RegionRetires.Count == 0 && GlobalSets.Count == 0 &&
        GlobalRetires.Count == 0 && SchemaSets.Count == 0 && Header is null && Format == 0;

    /// <summary>Sets the region payload (a section container) at <paramref name="pos"/>.</summary>
    public void SetRegion(RegionPos pos, ReadOnlySpan<byte> sections)
    {
        if (sections.Length > MaxRegionBytes)
        {
            throw new ArgumentException("Region payload exceeds the limit.", nameof(sections));
        }

        long key = pos.Key;
        RegionSets[key] = sections.ToArray();
        RegionRetires.Remove(key);
    }

    /// <summary>Marks the region at <paramref name="pos"/> as removed.</summary>
    public void RetireRegion(RegionPos pos)
    {
        long key = pos.Key;
        RegionSets.Remove(key);
        RegionRetires.Add(key);
    }

    /// <summary>Sets a global section payload. Names are lowercase letters, digits and underscores, up to 64 characters.</summary>
    public void SetGlobal(string name, ReadOnlySpan<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!ManifestCodec.IsValidGlobalName(name))
        {
            throw new ArgumentException("Invalid global section name: " + name, nameof(name));
        }

        GlobalSets[name] = payload.ToArray();
        GlobalRetires.Remove(name);
    }

    /// <summary>Marks a global section as removed.</summary>
    public void RetireGlobal(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        GlobalSets.Remove(name);
        GlobalRetires.Add(name);
    }

    /// <summary>Sets the opaque world header blob stored in the manifest.</summary>
    public void SetHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length > ManifestCodec.MaxHeaderBytes)
        {
            throw new ArgumentException("Header exceeds the limit.", nameof(header));
        }

        Header = header.ToArray();
    }

    /// <summary>Sets the current schema version for a section id.</summary>
    public void SetSchemaVersion(ushort sectionId, ushort version) => SchemaSets[sectionId] = version;

    /// <summary>
    /// Raises the format number of the world to at least <paramref name="format"/> with this commit, because something in it needs
    /// that format; it never falls. Everything in the world must be readable as that format then. When the number changes, the save
    /// before this one is not kept for recovery.
    /// </summary>
    public void RequireFormat(ushort format)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(format, WorldDirectory.CurrentFormat);
        Format = Math.Max(Format, format);
    }

    /// <summary>Applies <paramref name="other"/> on top of this snapshot (latest wins).</summary>
    internal void MergeFrom(WorldSnapshot other)
    {
        foreach (KeyValuePair<long, byte[]> kv in other.RegionSets)
        {
            RegionSets[kv.Key] = kv.Value;
            RegionRetires.Remove(kv.Key);
        }

        foreach (long key in other.RegionRetires)
        {
            RegionSets.Remove(key);
            RegionRetires.Add(key);
        }

        foreach (KeyValuePair<string, byte[]> kv in other.GlobalSets)
        {
            GlobalSets[kv.Key] = kv.Value;
            GlobalRetires.Remove(kv.Key);
        }

        foreach (string name in other.GlobalRetires)
        {
            GlobalSets.Remove(name);
            GlobalRetires.Add(name);
        }

        foreach (KeyValuePair<ushort, ushort> kv in other.SchemaSets)
        {
            SchemaSets[kv.Key] = kv.Value;
        }

        Format = Math.Max(Format, other.Format);
        if (other.Header is not null)
        {
            Header = other.Header;
        }
    }
}
