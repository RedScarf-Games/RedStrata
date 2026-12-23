using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;
using RedStrata.World;

namespace RedStrata.World.Fluids;

/// <summary>Fluid state of one cell: its material and its level (1..7 flowing, 8 source).</summary>
public readonly record struct FluidEntry(MaterialId Material, int Level);

/// <summary>Sparse map of fluid cells keyed by <see cref="FluidCells.Key"/>. Instance state only.</summary>
public sealed class FluidLevelMap
{
    /// <summary>Level of a source cell.</summary>
    public const int SourceLevel = 8;

    /// <summary>One map for each region, so that a region can be saved and forgotten without a look at the others.</summary>
    private readonly Dictionary<RegionPos, LongMap<FluidEntry>> _regions = new();

    /// <summary>The region of the last lookup: neighbouring cells are mostly in the same one.</summary>
    private RegionPos _lastPos;
    private LongMap<FluidEntry>? _last;

    /// <summary>Number of cells holding fluid.</summary>
    public int Count { get; private set; }

    /// <summary>Looks up a cell by packed key.</summary>
    public bool TryGet(long key, out FluidEntry entry)
    {
        if (Find(key) is { } map) return map.TryGetValue(key, out entry);
        entry = default;
        return false;
    }

    /// <summary>Stores or replaces a cell.</summary>
    public void Set(long key, FluidEntry entry)
    {
        LongMap<FluidEntry>? map = Find(key);
        if (map is null)
        {
            map = new LongMap<FluidEntry>();
            _regions.Add(_lastPos, map);
            _last = map;
        }

        if (!map.ContainsKey(key)) Count++;
        map[key] = entry;
    }

    /// <summary>Removes a cell if present.</summary>
    public void Remove(long key)
    {
        if (Find(key)?.Remove(key) ?? false) Count--;
    }

    /// <summary>Appends the keys of all cells of a region, in no particular order.</summary>
    public void CopyKeys(RegionPos region, List<long> into)
    {
        if (!_regions.TryGetValue(region, out LongMap<FluidEntry>? map)) return;
        foreach (KeyValuePair<long, FluidEntry> kv in map) into.Add(kv.Key);
    }

    /// <summary>Removes all cells of a region.</summary>
    public void RemoveRegion(RegionPos region)
    {
        if (!_regions.Remove(region, out LongMap<FluidEntry>? map)) return;
        Count -= map.Count;
        _last = null;
    }

    /// <summary>Map of the region of a cell, or null. Afterwards <see cref="_lastPos"/> is that region.</summary>
    private LongMap<FluidEntry>? Find(long key)
    {
        Int3 cell = FluidCells.Decode(key);
        RegionPos region = WorldLayout.RegionOfCell(cell.X, cell.Z);
        if (region == _lastPos && _last is not null) return _last;
        _lastPos = region;
        return _regions.TryGetValue(region, out _last) ? _last : null;
    }

    /// <summary>Order-independent hash of all cells, for comparing simulation states.</summary>
    public ulong Hash()
    {
        ulong sum = 0;
        foreach (LongMap<FluidEntry> map in _regions.Values)
        foreach (KeyValuePair<long, FluidEntry> kv in map)
        {
            ulong h = (ulong)kv.Key * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)(kv.Value.Level + 1) * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)(kv.Value.Material.Value + 1) * 0x94D049BB133111EBUL;
            h ^= h >> 31;
            h *= 0xD6E8FEB86659FD93UL;
            sum += h;
        }
        return sum;
    }
}
