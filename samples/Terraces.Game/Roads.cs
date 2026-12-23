using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Hosting;
using RedStrata.World;

namespace Terraces;

/// <summary>The columns with a road, one bit for each. They are saved with the region that they are in, and the ground draws them.</summary>
public sealed class Roads : IRegionData
{
    /// <summary>Columns along a side of a region.</summary>
    public const int Side = 128;

    private const int Words = Side * Side / 64;
    private readonly Dictionary<RegionPos, Map> _regions = [];
    private HostedWorld _world = null!;
    private int _changes;

    private sealed class Map
    {
        public readonly ulong[] Bits = new ulong[Words];
        public int Version;
    }

    string IRegionData.Key => "terraces:roads";
    ushort IRegionData.Version => 1;
    int IRegionData.MaxBytes => Words * sizeof(ulong);

    /// <summary>There is a road on a column. False where the land is not loaded.</summary>
    public bool this[int x, int z]
    {
        get
        {
            (int word, ulong bit) = Place(x, z);
            return _regions.TryGetValue(WorldLayout.RegionOfCell(x, z), out Map? map) && (map.Bits[word] & bit) != 0;
        }
    }

    /// <summary>The bits of a region, row by row along X; empty without a road.</summary>
    public ReadOnlySpan<ulong> Of(RegionPos region) => _regions.GetValueOrDefault(region)?.Bits;

    /// <summary>Regions that have or had a road since they were loaded.</summary>
    public IReadOnlyCollection<RegionPos> Regions => _regions.Keys;

    /// <summary>Another number after each change of the region.</summary>
    public int VersionOf(RegionPos region) => _regions.GetValueOrDefault(region)?.Version ?? 0;

    /// <summary>Makes or removes the road on a column of loaded land. False if nothing changes.</summary>
    internal bool Set(int x, int z, bool road)
    {
        if (this[x, z] == road) return false;
        RegionPos region = WorldLayout.RegionOfCell(x, z);
        _world.MarkRegionChanged(region);
        if (!_regions.TryGetValue(region, out Map? map)) _regions.Add(region, map = new Map());
        (int word, ulong bit) = Place(x, z);
        map.Bits[word] ^= bit;
        map.Version = ++_changes;
        return true;
    }

    /// <summary>Takes over what a server sent of a region. False if nothing changes.</summary>
    internal bool Show(in RoadTile tile)
    {
        ref Map? map = ref CollectionsMarshal.GetValueRefOrAddDefault(_regions, tile.Region, out _);
        map ??= new Map();
        bool changed = false;
        for (int row = 0; row < RoadTile.Side; row++)
        {
            ref ulong bits = ref map.Bits[tile.WordOf(row)];
            changed |= bits != tile.Rows[row];
            bits = tile.Rows[row];
        }

        if (changed) map.Version = ++_changes;
        if (!map.Bits.AsSpan().ContainsAnyExcept(0UL)) _regions.Remove(tile.Region);
        return changed;
    }

    void IRegionData.Attach(HostedWorld world) => _world = world;

    void IRegionData.Unload(RegionPos region) => _regions.Remove(region);

    bool IRegionData.Write(RegionPos region, ByteWriter output)
    {
        if (!_regions.TryGetValue(region, out Map? map) || !map.Bits.AsSpan().ContainsAnyExcept(0UL)) return false;
        foreach (ulong word in map.Bits) output.WriteU64(word);
        return true;
    }

    void IRegionData.Read(RegionPos region, ushort version, ReadOnlySpan<byte> data)
    {
        var input = new ByteReader(data);
        var map = new Map { Version = ++_changes };
        for (int i = 0; i < Words; i++) map.Bits[i] = input.ReadU64();
        _regions[region] = map;
    }

    private static (int Word, ulong Bit) Place(int x, int z)
    {
        int index = (MathX.FloorMod(z, Side) * Side) + MathX.FloorMod(x, Side);
        return (index / 64, 1UL << (index % 64));
    }
}
