using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World.Serialization;

namespace RedStrata.World.Fluids;

/// <summary>What a host needs to save, unload and wake the fluid of one region.</summary>
public sealed partial class FluidSimulator
{
    private readonly List<long> _regionKeys = new();

    /// <summary>Appends the levels of a region and the cells there that wait for a tick, in no particular order.</summary>
    public void CopyRegion(RegionPos region, List<StoredFluid> into)
    {
        _regionKeys.Clear();
        _levels.CopyKeys(region, _regionKeys);
        foreach (long key in _regionKeys)
        {
            _levels.TryGet(key, out FluidEntry entry);
            into.Add(new StoredFluid(FluidCells.Decode(key), entry.Material, entry.Level, _due.ContainsKey(key)));
        }

        foreach (long key in _queue)
        {
            Int3 cell = FluidCells.Decode(key);
            if (WorldLayout.RegionOfCell(cell.X, cell.Z) == region && !_levels.TryGet(key, out _))
            {
                into.Add(new StoredFluid(cell, MaterialId.Air, 0, true));
            }
        }
    }

    /// <summary>
    /// Takes over the stored cells of a region that was just loaded. A level that is known already is newer, and one whose cell
    /// holds something else is out of date.
    /// </summary>
    public void RegionLoaded(RegionPos region, IReadOnlyList<StoredFluid> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        for (int i = 0; i < stored.Count; i++) Restore(stored[i]);
    }

    private void Restore(in StoredFluid stored)
    {
        long key = FluidCells.Key(stored.Cell);
        if (FluidCells.Decode(key) != stored.Cell) return; // beyond the range of the simulator
        if (stored.Level > 0)
        {
            if (_query.Cell(stored.Cell).Fluid != stored.Material) return;
            if (!_levels.TryGet(key, out _)) _levels.Set(key, new FluidEntry(stored.Material, stored.Level));
        }

        if (stored.Waiting) Schedule(key, _now + 1);
    }

    /// <summary>Forgets a region that leaves memory.</summary>
    public void RegionUnloaded(RegionPos region)
    {
        _levels.RemoveRegion(region);
        int write = 0;
        for (int i = 0; i < _queue.Count; i++)
        {
            long key = _queue[i];
            Int3 cell = FluidCells.Decode(key);
            if (WorldLayout.RegionOfCell(cell.X, cell.Z) == region) _due.Remove(key);
            else _queue[write++] = key;
        }

        _queue.RemoveRange(write, _queue.Count - write);
    }

    /// <summary>
    /// Looks at the fluid on both sides of the border of a region that starts to simulate: what stopped there may flow on now.
    /// </summary>
    public void RegionStarted(RegionPos region)
    {
        const int Last = WorldLayout.RegionCells - 1;
        WakeWhere(region, static (x, z) => x is 0 or Last || z is 0 or Last);
        WakeWhere(new RegionPos(region.X - 1, region.Z), static (x, _) => x == Last);
        WakeWhere(new RegionPos(region.X + 1, region.Z), static (x, _) => x == 0);
        WakeWhere(new RegionPos(region.X, region.Z - 1), static (_, z) => z == Last);
        WakeWhere(new RegionPos(region.X, region.Z + 1), static (_, z) => z == 0);
    }

    private void WakeWhere(RegionPos region, Func<int, int, bool> which)
    {
        _regionKeys.Clear();
        _levels.CopyKeys(region, _regionKeys);
        foreach (long key in _regionKeys)
        {
            Int3 cell = FluidCells.Decode(key);
            if (which(MathX.FloorMod(cell.X, WorldLayout.RegionCells), MathX.FloorMod(cell.Z, WorldLayout.RegionCells))) Schedule(key, _now + 1);
        }
    }
}
