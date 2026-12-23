using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace RedStrata.World.Fluids;

/// <summary>
/// Deterministic, budgeted cellular fluid simulator. Fluid levels live in a <see cref="FluidLevelMap"/>
/// and are mirrored into the voxel world. Cells are processed in packed-key order within a tick. The fluid rule of a host that
/// names no other.
/// </summary>
public sealed partial class FluidSimulator : IFluidRule
{
    private static readonly Int3[] Horizontal = { new(0, 0, -1), new(1, 0, 0), new(0, 0, 1), new(-1, 0, 0) };
    private static readonly Int3 Down = new(0, -1, 0);

    private readonly IVoxelQuery _query;
    private readonly IVoxelWriter _writer;
    private readonly FluidRules _rules;
    private readonly Func<ChunkPos, bool> _isActive;
    private readonly Action<Int3>? _levelChanged;
    private readonly FluidLevelMap _levels = new();
    private readonly LongMap<ulong> _due = new();
    private readonly List<long> _queue = new();
    private readonly List<long> _batch = new();
    private readonly int[] _dirDist = new int[4];
    private readonly Int3[] _bfsCell = new Int3[256];
    private readonly int[] _bfsDepth = new int[256];
    private ulong _now;
    private bool _writing;

    /// <summary>Creates a simulator over a voxel world. Null arguments are rejected.</summary>
    /// <param name="query">Read access to the voxel world.</param>
    /// <param name="writer">Write access used to mirror fluid into the voxel world.</param>
    /// <param name="rules">Per-material fluid settings.</param>
    /// <param name="isActive">Chunks for which fluid may be read and written; others are deferred.</param>
    public FluidSimulator(IVoxelQuery query, IVoxelWriter writer, FluidRules rules, Func<ChunkPos, bool> isActive)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _isActive = isActive ?? throw new ArgumentNullException(nameof(isActive));
    }

    /// <summary>Creates the simulator of a host, for example with other <paramref name="rules"/> than the standard ones.</summary>
    public FluidSimulator(FluidContext context, FluidRules? rules = null)
        : this((context ?? throw new ArgumentNullException(nameof(context))).Voxels, context.Voxels, rules ?? new FluidRules(), context.IsActive)
    {
        _levelChanged = context.LevelChanged;
    }

    /// <summary>Current fluid state, keyed by <see cref="FluidCells.Key"/>.</summary>
    public FluidLevelMap Levels => _levels;

    /// <summary>Number of cells waiting to be processed.</summary>
    public int Pending => _queue.Count;

    /// <summary>Places a source block (level 8) and schedules its neighbourhood. Ignored on solid cells.</summary>
    public void AddSource(Int3 cell, MaterialId material)
    {
        if (_query.Solid(cell) || _query.IsMissing(cell)) return;
        _levels.Set(FluidCells.Key(cell), new FluidEntry(material, FluidLevelMap.SourceLevel));
        _levelChanged?.Invoke(cell);
        Write(cell, material, FluidLevelMap.SourceLevel);
        ScheduleAround(cell, material);
    }

    /// <summary>Removes a source block; its fluid drains through decay. Ignored if the cell is not a source.</summary>
    public void RemoveSource(Int3 cell)
    {
        long key = FluidCells.Key(cell);
        if (!_levels.TryGet(key, out FluidEntry entry) || entry.Level != FluidLevelMap.SourceLevel || _query.IsMissing(cell)) return;
        SetLevel(cell, key, entry.Material, 0);
    }

    /// <summary>Marks a cell and its six neighbours for processing on the next tick.</summary>
    public void Notify(Int3 cell)
    {
        ulong due = _now + 1;
        Schedule(FluidCells.Key(cell), due);
        for (int i = 0; i < 4; i++) Schedule(FluidCells.Key(cell + Horizontal[i]), due);
        Schedule(FluidCells.Key(cell + Down), due);
        Schedule(FluidCells.Key(cell - Down), due);
    }

    /// <summary>
    /// The cells from <paramref name="bottom"/> upwards were edited: the fluid in and next to them is looked at in the next tick,
    /// and fluid that the edit took away or built over has no level any more. For the edit events of the voxel world; ignores the
    /// simulator's own writes and changes no cell.
    /// </summary>
    public void CellsEdited(Int3 bottom, int count)
    {
        if (_writing || _levels.Count == 0 || FluidCells.Decode(FluidCells.Key(bottom)) != bottom) return;
        WakeLevel(bottom + Down);
        for (int i = 0; i < count; i++)
        {
            Int3 cell = bottom + new Int3(0, i, 0);
            long key = FluidCells.Key(cell);
            if (_levels.TryGet(key, out FluidEntry entry) && (_query.Solid(cell) || _query.Cell(cell).Fluid != entry.Material))
            {
                _levels.Remove(key);
                _levelChanged?.Invoke(cell);
            }

            WakeLevel(cell);
            for (int side = 0; side < 4; side++) WakeLevel(cell + Horizontal[side]);
        }

        WakeLevel(bottom + new Int3(0, count, 0));
    }

    private void WakeLevel(Int3 cell)
    {
        long key = FluidCells.Key(cell);
        if (_levels.TryGet(key, out _)) Schedule(key, _now + 1);
    }

    /// <summary>
    /// Processes up to <paramref name="budget"/> due cells for this tick. Cells beyond the budget, and cells in
    /// inactive chunks, are re-queued for the next tick.
    /// </summary>
    public void Tick(ulong tick, int budget)
    {
        _now = tick;
        _batch.Clear();
        int write = 0;
        for (int i = 0; i < _queue.Count; i++)
        {
            long key = _queue[i];
            if (_due[key] <= tick) _batch.Add(key);
            else _queue[write++] = key;
        }
        _queue.RemoveRange(write, _queue.Count - write);
        _batch.Sort();

        int used = 0;
        for (int i = 0; i < _batch.Count; i++)
        {
            long key = _batch[i];
            Int3 cell = FluidCells.Decode(key);
            if (used >= budget || !_isActive(new ChunkPos(cell.X >> 4, cell.Z >> 4)))
            {
                _due[key] = tick + 1;
                _queue.Add(key);
                continue;
            }
            _due.Remove(key);
            used++;
            Process(cell, key);
        }
    }

    /// <summary>Fluid may enter the cell. It stays out of placeholders, and a fluid that is one does not flow.</summary>
    private bool Open(Int3 cell) =>
        !_query.Solid(cell) && _isActive(new ChunkPos(cell.X >> 4, cell.Z >> 4)) && !_query.IsMissing(cell);

    private void Schedule(long key, ulong due)
    {
        if (_due.TryGetValue(key, out ulong current))
        {
            if (due < current) _due[key] = due;
            return;
        }
        _due[key] = due;
        _queue.Add(key);
    }

    private void ScheduleAround(Int3 cell, MaterialId material)
    {
        ulong due = _now + (ulong)_rules.Get(material).TicksPerStep;
        Schedule(FluidCells.Key(cell), due);
        for (int i = 0; i < 4; i++) Schedule(FluidCells.Key(cell + Horizontal[i]), due);
        Schedule(FluidCells.Key(cell + Down), due);
        Schedule(FluidCells.Key(cell - Down), due);
    }

    private void Write(Int3 cell, MaterialId material, int level)
    {
        MaterialId fluid = level > 0 ? material : MaterialId.Air;
        _writing = true;
        try
        {
            _writer.SetSpan(cell, _query.TerrainMaterial(cell), fluid, _query.TerrainFill(cell));
        }
        finally
        {
            _writing = false;
        }
    }

    /// <summary>Sets a cell's level (0 removes it) and reschedules its neighbourhood.</summary>
    private void SetLevel(Int3 cell, long key, MaterialId material, int level)
    {
        if (level <= 0) _levels.Remove(key);
        else _levels.Set(key, new FluidEntry(material, level));
        _levelChanged?.Invoke(cell);
        Write(cell, material, level);
        ScheduleAround(cell, material);
    }

    /// <summary>Raises a cell to at least <paramref name="level"/> if it is open. Never lowers a level.</summary>
    private void Push(Int3 cell, MaterialId material, int level)
    {
        if (!Open(cell)) return;
        long key = FluidCells.Key(cell);
        if (_levels.TryGet(key, out FluidEntry current) && current.Level >= level) return;
        SetLevel(cell, key, material, level);
    }
}
