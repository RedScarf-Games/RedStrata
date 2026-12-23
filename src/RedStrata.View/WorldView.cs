using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Collections;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Render.GL;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View;

/// <summary>
/// Shows the world of a <see cref="ColumnStreamer"/> around the viewer: builds section meshes on workers once the streamer has
/// the terrain and the light ready, and keeps the renderer up to date after edits. Main thread only. It does not own the
/// renderer or the streamer. Create one view per streamer and renderer at a time, and dispose it before both:
/// <see cref="Dispose"/> clears the renderer.
/// </summary>
/// <remarks>
/// The view covers <see cref="ColumnStreamer.Radius"/> around the focus of the streamer that is nearest to the focus of the
/// view, which itself only sets the order of the work. The view does not know the camera: for a player it is the eye, and for a
/// camera high above the land the place on the ground that it looks at.
/// </remarks>
public sealed partial class WorldView : IDisposable, IColumnViewer, INearLand
{
    private readonly ISectionSink _sink;
    private readonly ColumnStreamer _streamer;
    private readonly JobScheduler _scheduler;
    private readonly WorldViewOptions _options;
    private readonly ISectionBuilder _builder;
    private readonly TimeProvider _time;
    private readonly Logger _log;
    private readonly int _minSection;
    private readonly int _sectionCount;

    private readonly LongMap<ViewColumn> _columns = new();
    private readonly Stack<ViewColumn> _freeColumns = new();
    private readonly List<ViewColumn> _leaving = new();
    private ColumnOrder.Offset[] _order = [];

    private int _radius;
    private Double3 _focus;
    private int _centerX;
    private int _centerZ;
    private bool _hasFocus;
    private bool _placed;
    private bool _recenter;
    private bool _complete;

    // A section outside of the radius, or one that waits for its next attempt, needs another look.
    private bool _touched;
    private long _update;
    private long _updateStart;
    private long _versions;
    private int _resident;
    private int _resetCount;
    private long _coverVersion;
    private bool _disposed;

    /// <summary>
    /// Creates a view that is empty until the first <see cref="Update"/>. Requires a current GL context. Turns on the light of
    /// the streamer if it is off and the looks have a light delegate. If light is on already, the view shows that light, and the
    /// light delegate of the looks is not used.
    /// </summary>
    /// <exception cref="ArgumentException">The streamer has no workers.</exception>
    /// <exception cref="InvalidOperationException">The streamer already has a view.</exception>
    public WorldView(VoxelRenderer renderer, ColumnStreamer columns, BlockLooks looks, WorldViewOptions? options = null)
        : this(CreateSink(renderer, columns, looks, options ??= new WorldViewOptions()), columns, looks, options)
    {
    }

    internal WorldView(ISectionSink sink, ColumnStreamer columns, BlockLooks looks, WorldViewOptions options,
        ISectionBuilder? builder = null, TimeProvider? time = null)
    {
        Validate(columns, looks, options);
        looks = looks.WithPlaceholders(columns.Voxels.Materials);
        _sink = sink;
        _resetCount = sink.ResetCount;
        _streamer = columns;
        _scheduler = columns.Jobs!;
        Looks = looks;
        _options = options;
        _time = time ?? TimeProvider.System;
        _log = options.Logger ?? Logger.None;
        WorldLayout layout = columns.Voxels.Layout;
        _minSection = SectionMesher.MinSection(layout);
        _sectionCount = SectionMesher.MaxSectionExclusive(layout) - _minSection;
        if (columns.Light is null && looks.Light is not null)
        {
            columns.EnableLight(looks.Light);
        }

        _builder = builder ?? new CubeSectionBuilder(columns.Voxels, looks, columns.Light, options.SurfaceMesher);
        _jobs = new BuildJob?[MaxJobs + MaxGroup];
        _minSlots = _slots = Math.Clamp(JobsPerWorker * _scheduler.WorkerCount, JobsPerWorker, MaxJobs);
        _nearest = new Candidate[Math.Min(MaxJobs, MaxStartsPerPass)];
        columns.Attach(this, options.UnloadMargin);
        columns.Voxels.CellEdited += MarkAround;
        columns.Voxels.ColumnEdited += MarkAround;
    }

    /// <summary>Time per update for dropping columns, in milliseconds. At least one is dropped. Tests change it.</summary>
    internal double LeaveMs { get; set; } = 1;

    internal ColumnStreamer Columns => _streamer;

    /// <summary>With placeholders for removed content.</summary>
    internal BlockLooks Looks { get; }

    long INearLand.CoverVersion => _coverVersion;

    (int X, int Z) INearLand.CoverCenter => (_centerX, _centerZ);

    int INearLand.LastingRadius => _placed && !_disposed ? _radius + Math.Max(0, _options.UnloadMargin - 1) : -1;

    int INearLand.LoadRadius => _placed && !_disposed ? _radius : -1;

    bool INearLand.IsShown(int cx, int cz) =>
        _columns.TryGetValue(MathX.Pack(cx, cz), out ViewColumn? column) && column.Resident == _sectionCount;

    /// <summary>The light field of the streamer; null if there is none.</summary>
    public VoxelLightField? Light => _streamer.Light;

    /// <summary>Sections that are built and kept, those without anything to draw included.</summary>
    public int ResidentCount => _resident;

    /// <summary>Sections that workers are building, or that wait for their upload.</summary>
    public int InFlight => _inFlight;

    /// <summary>Largest <see cref="InFlight"/> for now. It grows while workers run out of work between two updates.</summary>
    internal int MaxInFlight => _slots;

    /// <summary>Sections that could be built now and wait for a worker.</summary>
    public int QueueLength => _pending.Count;

    /// <summary>
    /// Every section in the radius is built and current, and everything too far away is dropped. Stays false while a column is
    /// not ready, and also if a section failed three times.
    /// </summary>
    public bool IsComplete => _complete && _streamer.IsSettled && !_disposed;

    /// <summary>
    /// Call once per frame, after the focus of the streamer is set. Pumps the streamer. Does a limited amount of work and
    /// allocates nothing once the view is complete. After a restored graphics context it builds all meshes again, nearest first.
    /// </summary>
    /// <param name="focus">
    /// What is nearest to this place is built first: the eye of a player, or the ground in front of a camera that is far away. It is
    /// usually also a focus of the streamer. A position that is not finite is ignored.
    /// </param>
    public void Update(Double3 focus)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (double.IsFinite(focus.LengthSquared))
        {
            _focus = focus;
            _hasFocus = true;
        }

        if (!_hasFocus)
        {
            return;
        }

        try
        {
            UpdateParts();
        }
        finally
        {
            _builder.EndUpdate(); // also if the game goes on after an exception, because the world changes now
        }
    }

    private void UpdateParts()
    {
        _update++;
        _updateStart = Stopwatch.GetTimestamp();
        if (_resetCount != _sink.ResetCount)
        {
            _resetCount = _sink.ResetCount;
            ForgetMeshes();
        }

        _streamer.Pump(Limit(_options.LightMs));
        Place();
        if (_recenter)
        {
            _recenter = false;
            _complete = false;
            FindLeaving();
        }

        Leave();
        if (_placed && (!_complete || _touched))
        {
            HoldColumns();
        }

        Upload();
        long start = Stopwatch.GetTimestamp();
        double limit = Limit(_options.GatherMs);
        if (_placed && (!_complete || _touched))
        {
            Enqueue(start, limit / 2);
        }

        // Half of the time is for the workers in any case, or they would idle on a slow device.
        double left = limit - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        StartBuilds(Stopwatch.GetTimestamp(), Math.Max(left, limit / 2));
        if (!_complete)
        {
            _complete = CheckComplete();
        }
    }

    /// <summary>What a kind of work may take, in milliseconds: its own limit, or what is left of the update.</summary>
    private double Limit(double own) => Math.Clamp(_options.FrameMs - Stopwatch.GetElapsedTime(_updateStart).TotalMilliseconds, 0, own);

    /// <summary>
    /// Builds the sections around a cell again and updates the light. The view and the streamer do this themselves for
    /// <see cref="VoxelWorld.CellEdited"/> and <see cref="VoxelWorld.ColumnEdited"/>.
    /// </summary>
    public void Invalidate(Int3 cell)
    {
        if (_disposed)
        {
            return;
        }

        _streamer.OnCellEdited(cell);
        MarkAround(cell);
    }

    private void MarkAround(Int3 cell) => MarkAround(cell, 1);

    /// <summary>For <paramref name="count"/> cells, counted upwards from <paramref name="cell"/>.</summary>
    private void MarkAround(Int3 cell, int count)
    {
        // Faces and corner shading read one cell further, diagonals included. Smooth land reads more, but only up and down.
        int reachY = _streamer.Voxels.Materials.HasSmooth ? SmoothLand.ReachY : 1;
        int minX = SectionOf((long)cell.X - 1), minY = SectionOf((long)cell.Y - reachY), minZ = SectionOf((long)cell.Z - 1);
        int maxX = SectionOf((long)cell.X + 1), maxY = SectionOf((long)cell.Y + count - 1 + reachY), maxZ = SectionOf((long)cell.Z + 1);
        for (int cz = minZ; cz <= maxZ; cz++)
        {
            uint alongZ = Around(cz, minZ, maxZ, 3);
            for (int cx = minX; cx <= maxX; cx++)
            {
                if (_columns.TryGetValue(MathX.Pack(cx, cz), out ViewColumn? column))
                {
                    uint across = Around(cx, minX, maxX, 1) * alongZ;
                    for (int sy = minY; sy <= maxY; sy++)
                    {
                        MarkStale(column, sy - _minSection, StaleReason.Edit, across * Around(sy, minY, maxY, 9));
                    }
                }
            }
        }
    }

    /// <summary>Those of a place and its two neighbours that are in a range, as bits that lie <paramref name="step"/> apart.</summary>
    private static uint Around(int at, int min, int max, int step) => (at > min ? 1u : 0) | (1u << step) | (at < max ? 1u << (2 * step) : 0);

    /// <summary>
    /// Builds everything again and solves the light anew. For changed textures or changed data behind the
    /// <see cref="BlockLooks"/> delegates. Inside the radius the old meshes stay until the new ones are ready; beyond it they
    /// are removed.
    /// </summary>
    public void InvalidateAll()
    {
        if (_disposed)
        {
            return;
        }

        _streamer.ResetLight();
        _pending.Clear();
        foreach (KeyValuePair<long, ViewColumn> entry in _columns)
        {
            MarkColumnStale(entry.Value);
            foreach (ref SectionState section in entry.Value.Sections.AsSpan())
            {
                section.Queued = false;
            }
        }

        _complete = false;
    }

    /// <summary>
    /// The sink has lost all meshes. The world is still the same, so the light and the results of running jobs stay valid.
    /// </summary>
    private void ForgetMeshes()
    {
        _pending.Clear();
        foreach (KeyValuePair<long, ViewColumn> entry in _columns)
        {
            ViewColumn column = entry.Value;
            foreach (ref SectionState section in column.Sections.AsSpan())
            {
                section.Shown = 0;
                section.Queued = false;
            }

            (column.Stale, column.Unlisted, column.Resident) = (_sectionCount, true, 0);
        }

        _resident = 0;
        _coverVersion++;
        _complete = false;
    }

    /// <summary>
    /// Ends the subscriptions, waits up to 2 seconds for running jobs and removes all sections from the renderer. The streamer
    /// keeps its columns only if it has light.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _streamer.Voxels.CellEdited -= MarkAround;
        _streamer.Voxels.ColumnEdited -= MarkAround;
        foreach (BuildJob? job in _jobs)
        {
            job?.Cancel();
        }

        long start = Stopwatch.GetTimestamp();
        foreach (BuildJob? job in _jobs)
        {
            TimeSpan left = TimeSpan.FromSeconds(2) - Stopwatch.GetElapsedTime(start);
            if (job?.Handle?.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero) == true)
            {
                job.Free(); // otherwise the worker still reads what would be used again
            }
        }

        _inFlight = 0;
        _columns.Clear();
        _freeColumns.Clear();
        _leaving.Clear();
        _pending.Clear();
        _groups.Clear();
        _resident = 0;
        _coverVersion++;
        _streamer.Detach(this);
        _sink.Dispose();
    }

    /// <inheritdoc />
    void IColumnViewer.ColumnStale(int cx, int cz)
    {
        if (_columns.TryGetValue(MathX.Pack(cx, cz), out ViewColumn? column))
        {
            MarkColumnStale(column);
            _complete = false;
        }
    }

    /// <inheritdoc />
    void IColumnViewer.LightChanged(Int3 section)
    {
        // What was never built will read the new light anyway.
        if (_columns.TryGetValue(MathX.Pack(section.X, section.Z), out ViewColumn? column)
            && (uint)(section.Y - _minSection) < (uint)_sectionCount
            && column.Sections[section.Y - _minSection] is { Shown: not 0 } or { Building: not 0 })
        {
            MarkStale(column, section.Y - _minSection, StaleReason.Light);
        }
    }

    private static RendererSink CreateSink(VoxelRenderer renderer, ColumnStreamer columns, BlockLooks looks, WorldViewOptions options)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        Validate(columns, looks, options);
        return new RendererSink(renderer, looks);
    }

    private static void Validate(ColumnStreamer columns, BlockLooks looks, WorldViewOptions options)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(looks);
        ArgumentNullException.ThrowIfNull(options);
        if (columns.Jobs is null)
        {
            throw new ArgumentException("A view needs a column streamer with a job scheduler.", nameof(columns));
        }

        if (columns.HasView)
        {
            throw new InvalidOperationException("The column streamer already has a view. Dispose that one first.");
        }

        if (options.UnloadMargin is < 0 or > WorldViewOptions.MaxUnloadMargin)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.UnloadMargin, "UnloadMargin must be from 0 to 16.");
        }

        if (!(options.LightMs >= 0 && options.GatherMs >= 0 && options.UploadMs >= 0 && options.FrameMs >= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The time limits must not be negative.");
        }
    }

    private enum StaleReason : byte
    {
        /// <summary>Only the light is different. The shape is the same, so the section may change on its own.</summary>
        Light,

        /// <summary>The surroundings were read or lit anew.</summary>
        Reset,

        /// <summary>Cells have changed, and the neighbours that show them have to change with it.</summary>
        Edit,
    }

    private static int SectionOf(long cell) => (int)(cell >> 4);

    /// <summary>Follows the radius of the streamer and its focus that is nearest to that of the view.</summary>
    private void Place()
    {
        if (_radius != _streamer.Radius)
        {
            _radius = _streamer.Radius;
            _order = ColumnOrder.Create(_radius + _options.UnloadMargin);
            _recenter = true;
            _coverVersion++;
        }

        bool placed = false;
        int x = 0, z = 0;
        double nearest = double.PositiveInfinity;
        foreach ((int cx, int cz) in _streamer.Focuses)
        {
            const double Half = WorldLayout.ChunkSize / 2.0;
            double dx = (cx * (double)WorldLayout.ChunkSize) + Half - _focus.X, dz = (cz * (double)WorldLayout.ChunkSize) + Half - _focus.Z;
            double distance = (dx * dx) + (dz * dz);
            if (!placed || distance < nearest)
            {
                (placed, nearest, x, z) = (true, distance, cx, cz);
            }
        }

        if (placed != _placed || x != _centerX || z != _centerZ)
        {
            (_placed, _centerX, _centerZ) = (placed, x, z);
            _recenter = true;
            _coverVersion++;
        }
    }

    private int RingOf(int cx, int cz) =>
        _placed ? Math.Max(Math.Abs(cx - _centerX), Math.Abs(cz - _centerZ)) : int.MaxValue;

    /// <summary>All columns of the radius are there and have nothing to build.</summary>
    private bool CheckComplete()
    {
        if (!_placed || _leaving.Count > 0)
        {
            return false;
        }

        foreach (ColumnOrder.Offset o in _order)
        {
            if (o.Ring <= _radius
                && !(_columns.TryGetValue(MathX.Pack(_centerX + o.Dx, _centerZ + o.Dz), out ViewColumn? column) && column.Stale == 0))
            {
                return false;
            }
        }

        return true;
    }

    private void MarkColumnStale(ViewColumn column)
    {
        for (int i = 0; i < _sectionCount; i++)
        {
            MarkStale(column, i, StaleReason.Reset);
        }
    }

    private void MarkStale(ViewColumn column, int index, StaleReason reason, uint links = 0)
    {
        if ((uint)index >= (uint)_sectionCount)
        {
            return;
        }

        ref SectionState section = ref column.Sections[index];
        if (section.Shown == section.Version)
        {
            column.Stale++;
        }

        column.Unlisted = true;
        section.Version = ++_versions;
        section.Failures = reason == StaleReason.Light ? section.Failures : (byte)0;
        if (reason == StaleReason.Edit)
        {
            section.EditedAt = section.EditedAt == 0 ? _time.GetTimestamp() : section.EditedAt;
            section.Links |= links;
        }

        if (RingOf(column.Cx, column.Cz) <= _radius)
        {
            _complete = false;
        }
        else
        {
            _touched = true;
        }
    }
}
