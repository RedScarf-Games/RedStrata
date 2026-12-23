using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Collections;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>
/// Keeps the terrain and the light of a <see cref="VoxelWorld"/> ready around one or more places. It owns the light field, which
/// game rules, a view and headless runs share. Main thread only. It does nothing until light is enabled or a view uses it, and
/// it serves one view at a time. Nothing else may request or release columns of the terrain cache of the world.
/// </summary>
/// <remarks>
/// Light arrives at a different time on every run, so it is not deterministic state: nothing that another machine computes
/// again may depend on it.
/// </remarks>
public sealed partial class ColumnStreamer : IDisposable
{
    /// <summary>Smallest allowed <see cref="Radius"/>.</summary>
    internal const int MinRadius = 2;

    /// <summary>Largest allowed <see cref="MaxRadius"/>.</summary>
    internal const int LargestRadius = 32;

    /// <summary>Chunks beyond the radius with terrain.</summary>
    private const int TerrainRing = 2;

    /// <summary>Chunks beyond the radius with light.</summary>
    private const int LightRing = 1;

    /// <summary>Cell coordinates of all columns in reach fit into an int.</summary>
    private const int MaxChunk = 1 << 26;

    /// <summary>Columns that one pump may add.</summary>
    private const int MaxNewColumns = 128;

    /// <summary>Columns that one pump without a clock drops.</summary>
    private const int LeavesPerPump = 32;

    /// <summary>Calls of <see cref="PumpVisits"/> without an update of the view after which they do the work themselves.</summary>
    internal const int MaxStepsWithoutPump = 8;

    private readonly Func<int, int, bool> _isColumnLoaded;
    private readonly Logger _log;
    private readonly LongMap<StreamColumn> _columns = new();
    private readonly Stack<StreamColumn> _freeColumns = new();
    private readonly List<StreamColumn> _leaving = new();
    private readonly List<(int Cx, int Cz)> _focuses = new();
    private readonly List<(int Cx, int Cz)> _newFocuses = new();
    private ColumnOrder.Offset[] _order;
    private IColumnViewer? _viewer;
    private int _radius;
    private int _margin = 2;
    private bool _recenter;

    // Something in reach is not requested or not ready yet.
    private bool _missing = true;
    private int _warnedCapacity;
    private bool _disposed;
    private int _stepsSincePump;

    /// <summary>Creates a streamer that is idle and has no focus.</summary>
    /// <param name="voxels">The world. It must outlive the streamer.</param>
    /// <param name="jobs">
    /// Workers of the terrain cache, and of the view. Null: no terrain is streamed, as in worlds attached to a server.
    /// </param>
    /// <param name="isColumnLoaded">
    /// True when the saved chunks of a column (chunk x, z) are loaded. Called often, so it must be cheap. No cell of a column is
    /// read before that. If the chunks of a column are unloaded near a focus and loaded again later, call
    /// <see cref="InvalidateColumn"/>.
    /// </param>
    /// <param name="maxRadius">Largest <see cref="Radius"/> in chunks, 2 to 32.</param>
    /// <param name="log">Gets failures of the light delegate and a terrain cache that is too small.</param>
    /// <exception cref="ArgumentException">The terrain cache of the world is too small for <paramref name="maxRadius"/>.</exception>
    public ColumnStreamer(VoxelWorld voxels, JobScheduler? jobs, Func<int, int, bool> isColumnLoaded, int maxRadius, Logger? log = null)
    {
        ArgumentNullException.ThrowIfNull(voxels);
        ArgumentNullException.ThrowIfNull(isColumnLoaded);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRadius, MinRadius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRadius, LargestRadius);
        if (jobs is not null && voxels.Terrain is { } terrain && terrain.Capacity < ColumnsWithin(maxRadius + TerrainRing))
        {
            throw new ArgumentException(
                $"The terrain cache holds {terrain.Capacity} columns, but a radius of {maxRadius} needs {ColumnsWithin(maxRadius + TerrainRing)}.",
                nameof(maxRadius));
        }

        Voxels = voxels;
        Jobs = jobs;
        MaxRadius = maxRadius;
        _isColumnLoaded = isColumnLoaded;
        _log = log ?? Logger.None;
        _radius = maxRadius;
        _order = ColumnOrder.Create(maxRadius + TerrainRing);
        voxels.CellEdited += OnCellEdited;
        voxels.ColumnEdited += OnCellsEdited;
    }

    /// <summary>The world.</summary>
    public VoxelWorld Voxels { get; }

    /// <summary>The workers; null if no terrain is streamed.</summary>
    public JobScheduler? Jobs { get; }

    /// <summary>Largest allowed <see cref="Radius"/>.</summary>
    public int MaxRadius { get; }

    /// <summary>
    /// Distance in chunks around every focus, 2 to <see cref="MaxRadius"/>, as a square. Columns in it get terrain and light, and
    /// so does what is needed around them. A change takes effect in the next pump.
    /// </summary>
    public int Radius
    {
        get => _radius;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, MinRadius);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxRadius);
            if (value != _radius)
            {
                _radius = value;
                _order = ColumnOrder.Create(value + TerrainRing);
                _recenter = true;
            }
        }
    }

    /// <summary>
    /// Nothing is left to drop or to solve for now. It says nothing about columns that are not loaded or have no terrain yet.
    /// </summary>
    internal bool IsSettled => !_recenter && _leaving.Count == 0 && !_lightBusy && !_lightWaits;

    /// <summary>A view uses this streamer.</summary>
    internal bool HasView => _viewer is not null;

    /// <summary>Chunk positions of the focuses, each once.</summary>
    internal List<(int Cx, int Cz)> Focuses => _focuses;

    /// <summary>Columns that are held, for tests.</summary>
    internal int ColumnCount => _columns.Count;

    /// <summary>Time per <see cref="Pump"/> for dropping columns, in milliseconds. At least one is dropped. Tests change it.</summary>
    internal double LeaveMs { get; set; } = 0.5;

    private bool IsIdle => _viewer is null && Light is null;

    /// <summary>
    /// Sets the places to keep ready, for example the players. The positions are copied; it is cheap to call every step.
    /// Positions that are not finite are ignored, and if all are, the old places stay. An empty span drops everything.
    /// </summary>
    public void SetFocus(ReadOnlySpan<Double3> focuses)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _newFocuses.Clear();
        foreach (Double3 focus in focuses)
        {
            if (double.IsFinite(focus.LengthSquared))
            {
                (int, int) chunk = (ChunkOf(focus.X), ChunkOf(focus.Z));
                if (!_newFocuses.Contains(chunk))
                {
                    _newFocuses.Add(chunk);
                }
            }
        }

        if ((_newFocuses.Count == 0 && !focuses.IsEmpty) || SameFocuses())
        {
            return;
        }

        _focuses.Clear();
        _focuses.AddRange(_newFocuses);
        _recenter = true;
    }

    /// <summary>
    /// Requests and drops columns and solves light, for about this long in all. Light gets the time that is left, but at least
    /// one slice, so that it is ready some day. A view calls it in every update.
    /// </summary>
    public void Pump(double milliseconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!(milliseconds >= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds), milliseconds, "The time must not be negative.");
        }

        if (IsIdle)
        {
            return;
        }

        _stepsSincePump = 0;
        long start = Stopwatch.GetTimestamp();
        Recenter();
        while (_leaving.Count > 0)
        {
            LeaveOne();
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= LeaveMs)
            {
                break;
            }
        }

        Stream();
        while (Solve(LightSlice) && Stopwatch.GetElapsedTime(start).TotalMilliseconds < milliseconds)
        {
        }

        ReportLight();
    }

    /// <summary>
    /// Like <see cref="Pump"/>, but limited by the number of cells the light solver visits instead of the clock. For rules,
    /// servers and tests. Does nothing while a view is updated regularly, because the view pumps within the time of its frame.
    /// </summary>
    public void PumpVisits(int visits)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(visits);
        if (IsIdle || (_viewer is not null && ++_stepsSincePump <= MaxStepsWithoutPump))
        {
            return;
        }

        Recenter();
        for (int i = 0; i < LeavesPerPump && _leaving.Count > 0; i++)
        {
            LeaveOne();
        }

        Stream();
        Solve(visits);
        ReportLight();
    }

    /// <summary>The column (chunk x, z) is loaded, its terrain is ready and, with light on, it is lit.</summary>
    public bool IsReady(int cx, int cz) => IsReadable(cx, cz) && (Light is null || Light.IsColumnLit(cx, cz));

    /// <summary>
    /// Solves the light of a column (chunk x, z) and its 8 neighbours anew and makes the view build them again. For changes
    /// that raise neither <see cref="VoxelWorld.CellEdited"/> nor <see cref="VoxelWorld.ColumnEdited"/>, such as loaded chunks.
    /// </summary>
    public void InvalidateColumn(int cx, int cz)
    {
        if (!_disposed)
        {
            Relight(cx, cz);
        }
    }

    /// <summary>
    /// Releases the terrain it requested and all light. Dispose the view first. The world and the workers are not disposed.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Voxels.CellEdited -= OnCellEdited;
        Voxels.ColumnEdited -= OnCellsEdited;
        DropAll();
        _freeColumns.Clear();
        _viewer = null;
    }

    /// <summary>Makes a view the user of this streamer. Columns are kept for some chunks beyond the radius.</summary>
    internal void Attach(IColumnViewer viewer, int margin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_viewer is not null)
        {
            throw new InvalidOperationException("The column streamer already has a view. Dispose that one first.");
        }

        _viewer = viewer;
        _margin = margin;
        _recenter = true;
    }

    /// <summary>The view is disposed. Light goes on without it; if there is none, everything is released.</summary>
    internal void Detach(IColumnViewer viewer)
    {
        if (!ReferenceEquals(_viewer, viewer))
        {
            return;
        }

        _viewer = null;
        if (IsIdle)
        {
            DropAll();
        }
    }

    private static int ColumnsWithin(int radius) => ((2 * radius) + 1) * ((2 * radius) + 1);

    private static int ChunkOf(double v) => (int)Math.Clamp(Math.Floor(v / WorldLayout.ChunkSize), -MaxChunk, MaxChunk);

    private bool SameFocuses()
    {
        if (_newFocuses.Count != _focuses.Count)
        {
            return false;
        }

        for (int i = 0; i < _focuses.Count; i++)
        {
            if (_focuses[i] != _newFocuses[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Chunks to the nearest focus.</summary>
    private int RingOf(StreamColumn column)
    {
        int ring = int.MaxValue;
        foreach ((int cx, int cz) in _focuses)
        {
            ring = Math.Min(ring, Math.Max(Math.Abs(column.Cx - cx), Math.Abs(column.Cz - cz)));
        }

        return ring;
    }

    /// <summary>Square of the distance to the nearest focus in chunks, by which <see cref="ColumnOrder"/> sorts.</summary>
    private int DistanceSquared(StreamColumn column)
    {
        long nearest = int.MaxValue;
        foreach ((int cx, int cz) in _focuses)
        {
            long dx = column.Cx - cx, dz = column.Cz - cz;
            nearest = Math.Min(nearest, (dx * dx) + (dz * dz));
        }

        return (int)nearest;
    }

    /// <summary>Lists what is too far away after a focus moved to another chunk.</summary>
    private void Recenter()
    {
        if (!_recenter)
        {
            return;
        }

        _recenter = false;
        _missing = true;
        _leaving.Clear();
        foreach (KeyValuePair<long, StreamColumn> entry in _columns)
        {
            if (RingOf(entry.Value) > _radius + _margin + LightRing)
            {
                _leaving.Add(entry.Value);
            }
        }
    }

    /// <summary>Drops one of the listed columns, or its light. All of them can be thousands after a jump.</summary>
    private void LeaveOne()
    {
        StreamColumn column = _leaving[^1];
        _leaving.RemoveAt(_leaving.Count - 1);
        KeepLightEdits(column);
        DropLight(column);
        if (RingOf(column) > _radius + _margin + TerrainRing)
        {
            DropTerrain(column);
            _columns.Remove(MathX.Pack(column.Cx, column.Cz));
            _freeColumns.Push(column);
        }
    }

    /// <summary>Requests terrain and light, nearest columns first.</summary>
    private void Stream()
    {
        TerrainCache? terrain = Jobs is null ? null : Voxels.Terrain;
        terrain?.Pump();
        Light?.Jobs?.NextPump();
        if (!_missing)
        {
            return;
        }

        // A short queue: requests for places that were left must not delay the meshes next to the viewer.
        // Light jobs are few and do not count.
        int waiting = Jobs is null ? 0 : Math.Max(0, Jobs.PendingCount - (Light?.Jobs?.Unfinished ?? 0));
        int room = Jobs is null ? 0 : Math.Max(32, 8 * Jobs.WorkerCount) - waiting;
        bool full = false;
        int fullAt = 0;
        int last = _columns.Count + MaxNewColumns;
        _missing = false;
        _lightWaits = false;
        CountUnlit();
        foreach (ColumnOrder.Offset o in _order)
        {
            foreach ((int cx, int cz) in _focuses)
            {
                if (_columns.Count >= last)
                {
                    _missing = true;
                    _lightWaits = Light is not null;
                    goto done;
                }

                StreamColumn column = Hold(cx + o.Dx, cz + o.Dz);
                if (terrain is not null && !(column.HoldsTerrain && terrain.IsReady(column.Cx, column.Cz)))
                {
                    _missing = true;
                    if (!full && (column.HoldsTerrain || room > 0))
                    {
                        // Asking again for a column whose generator failed makes the cache try once more.
                        room -= column.HoldsTerrain ? 0 : 1;
                        column.HoldsTerrain = terrain.Request(column.Cx, column.Cz);
                        full = !column.HoldsTerrain;
                        fullAt = (o.Dx * o.Dx) + (o.Dz * o.Dz);
                    }
                }

                if (Light is not null && o.Ring <= _radius + LightRing && !column.HoldsLight)
                {
                    RequestLight(column);
                }
            }
        }

        done:
        if (full)
        {
            MakeRoom(terrain!, fullAt);
        }
    }

    /// <summary>
    /// The terrain cache is full: gives back the columns that are only kept in case a focus returns. If there are none, the
    /// focuses need more than fits, and all of them lose their outermost columns, so that each has its surroundings.
    /// </summary>
    /// <param name="terrain">The cache.</param>
    /// <param name="wanted">Square of the distance, in chunks, of the nearest column that found no room.</param>
    private void MakeRoom(TerrainCache terrain, int wanted)
    {
        if (terrain.PendingCancelled > 0)
        {
            return; // room that was made already and is free after the next pumps
        }

        bool dropped = false;
        int farthest = 0;
        foreach (KeyValuePair<long, StreamColumn> entry in _columns)
        {
            if (!entry.Value.HoldsTerrain)
            {
                continue;
            }

            if (RingOf(entry.Value) > _radius + TerrainRing)
            {
                DropTerrain(entry.Value);
                dropped = true;
            }
            else
            {
                farthest = Math.Max(farthest, DistanceSquared(entry.Value));
            }
        }

        // Only columns farther away than the wanted one go. Requests are made in the same order, so this comes to rest.
        if (!dropped && farthest > wanted)
        {
            int limit = (wanted + farthest) / 2;
            foreach (KeyValuePair<long, StreamColumn> entry in _columns)
            {
                if (DistanceSquared(entry.Value) > limit)
                {
                    DropTerrain(entry.Value);
                }
            }
        }

        int needed = _focuses.Count * ColumnsWithin(_radius + TerrainRing);
        if (terrain.Capacity < needed && _warnedCapacity < needed)
        {
            _warnedCapacity = needed;
            _log.Warn(
                $"The terrain cache holds {terrain.Capacity} columns, but {_focuses.Count} focuses with a radius of {_radius} can need {needed}. Some columns may never be ready.");
        }
    }

    private StreamColumn Hold(int cx, int cz)
    {
        ref StreamColumn? slot = ref _columns.GetValueRefOrAddDefault(MathX.Pack(cx, cz), out bool existed)!;
        if (!existed)
        {
            if (!_freeColumns.TryPop(out slot))
            {
                slot = new StreamColumn();
            }

            (slot.Cx, slot.Cz) = (cx, cz);
        }

        return slot!;
    }

    private void DropTerrain(StreamColumn column)
    {
        if (column.HoldsTerrain)
        {
            Voxels.Terrain?.Release(column.Cx, column.Cz);
            column.HoldsTerrain = false;
        }
    }

    private void DropAll()
    {
        ResetLight();
        foreach (KeyValuePair<long, StreamColumn> entry in _columns)
        {
            DropTerrain(entry.Value);
            entry.Value.Unlit = false;
            _freeColumns.Push(entry.Value);
        }

        _columns.Clear();
        _leaving.Clear();
        _unlit.Clear();
        _recenter = true;
    }

    /// <summary>The cells of the column can be read: its saved chunks and its terrain are there.</summary>
    private bool IsReadable(int cx, int cz) =>
        (Voxels.Terrain is not { } terrain || terrain.IsReady(cx, cz)) && _isColumnLoaded(cx, cz);
}
