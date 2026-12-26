using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Physics.Bodies;
using RedStrata.Simulation;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.Physics;
using RedStrata.World.Fluids;
using RedStrata.World.Generation;
using RedStrata.World.Regions;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>
/// Composes a voxel world, residency, persistence, entities, simulation and physics
/// into one host. Single-threaded: call every member from one thread.
/// <para>
/// Every cell edit that lands in a region that is not in memory is recorded in a pending-edit journal. The last write wins
/// for each cell and layer: terrain with fluid is one layer, the block is the other. When the region loads, its saved chunks
/// are installed and the journal is replayed on top, so raw <see cref="Voxels"/> writes remain safe because of the journal. <see cref="SetBlock"/>
/// and <see cref="SetSpan"/> are a convenience that loads the region first. Column and object writes
/// (<see cref="VoxelWorld.SetColumn"/>, <see cref="VoxelWorld.RevertColumn"/>, <see cref="VoxelWorld.AddObject"/>,
/// <see cref="VoxelWorld.RemoveObject"/>) are not journaled and throw <see cref="InvalidOperationException"/> there: call
/// <see cref="EnsureLoaded"/> first.
/// </para>
/// </summary>
public sealed partial class HostedWorld : IDisposable
{
    /// <summary>Identity file of format 1, replaced by <see cref="WorldRecord"/>.</summary>
    private const string OldIdentityName = "hosting_identity";

    /// <summary>Per-region cap on journaled cells before a synchronous load is forced at the next Tick or SaveAll.</summary>
    /// <remarks>
    /// The journal never drops an entry. Growth is bounded only while loads succeed: a region that cannot be loaded keeps its
    /// journal (and is never written over on disk), so its entries accumulate until it loads or the host is disposed.
    /// </remarks>
    public const int MaxPendingCellsPerRegion = 4096;

    private readonly HostedWorldOptions _options;
    private readonly Dictionary<RegionPos, Dictionary<Int3, WaitingEdit>> _pending = new();
    private readonly HashSet<RegionPos> _overflow = new();
    private readonly List<RegionPos> _scratch = new();
    private readonly List<RegionPos> _overflowScratch = new();
    private readonly List<RegionPos> _replayScratch = new();
    private bool _replaying;

    /// <summary>Regions edited since their last successful save by this host.</summary>
    private readonly HashSet<RegionPos> _voxelDirty = new();

    /// <summary>Regions whose voxel data this host has saved (or that the coordinator staged) at least once.</summary>
    /// <summary>Regions the last SaveAll meant to write but could not. Covers entity-only changes, which are not in _voxelDirty.</summary>
    private readonly HashSet<RegionPos> _saveFailed = new();

    /// <summary>Players whose stored record the game has read or written, so that a write replaces nothing unseen.</summary>
    private readonly HashSet<ulong> _seenPlayers = new();
    private readonly HashSet<ulong> _damagedPlayers = new();

    /// <summary>Players whose record could not be read when the game last asked for it.</summary>
    private readonly HashSet<ulong> _unreadPlayers = new();

    /// <summary>Players whose stored record the game called damaged and has not replaced yet.</summary>
    private readonly HashSet<ulong> _refusedRecords = new();
    private readonly IFileSystem _files;
    private readonly WorldDirectory _directory;
    private readonly WorldPersistence _persistence;
    private readonly RegionResidency _residency;
    private readonly ResidencyStorageBridge _bridge;
    private readonly RegionActivity _activity;
    private readonly IFluidRule _fluid;
    private readonly SimulationHost _sim;
    private readonly VoxelWorld _voxels;
    private readonly PhysicsWorld _physics;
    private readonly VoxelCollisionSource _collision;
    private readonly VoxelFluidSource _fluids;
    private readonly List<RegionWake> _woken = new();
    private readonly List<Int3> _replayed = new();

    /// <summary>Regions that came into memory and are not announced yet.</summary>
    private readonly List<RegionPos> _arrived = new();

    /// <summary>The same for the fluid rule, which hears of them first.</summary>
    private readonly List<RegionPos> _arrivedFluid = new();

    private readonly List<RegionPos> _frozen = new();
    private readonly List<ChunkPos> _chunks = new();
    private readonly Func<RegionPos, bool> _isResident;
    private readonly Func<ChunkPos, bool> _isActive;
    private Double3[] _focus = Array.Empty<Double3>();
    private RegionResidency.Viewer[] _viewers = Array.Empty<RegionResidency.Viewer>();
    private int _focusCount;
    private long _tick;

    /// <summary>Simulated time in nanoseconds: the clock of residency. Stands still while nobody ticks the world.</summary>
    private long _elapsed;
    private readonly long _tickNanos;
    private readonly List<BodyHandle> _bodies = new();
    private bool _releasing;
    private bool _disposed;
    private bool _identityPending;
    private string? _loggedProblem;
    private readonly WorldRecord _record;

    /// <summary>The identity file of a world of format 1, until <see cref="CompleteRecord"/> has compared its codecs.</summary>
    private readonly byte[]? _oldIdentity;
    private readonly bool _paletteChanged;

    /// <summary>Creates or reopens the world at <see cref="HostedWorldOptions.Root"/>.</summary>
    /// <exception cref="WorldMismatchException">The stored world identity does not match the options.</exception>
    /// <exception cref="StorageCorruptException">
    /// The world record is damaged, or the manifest is missing or damaged and the previous one cannot be used.
    /// </exception>
    /// <exception cref="StorageVersionException">A newer version of the engine or of the game saved the world.</exception>
    /// <exception cref="WorldLockedException">The directory is in use or cannot be locked.</exception>
    /// <exception cref="IOException">The directory cannot be read or written.</exception>
    public HostedWorld(HostedWorldOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Root);
        ArgumentNullException.ThrowIfNull(options.Generator);
        ArgumentNullException.ThrowIfNull(options.Materials);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.FluidBudget);
        _options = options;
        var gameData = new RegionDataSet(options.RegionData);
        options.Materials.Freeze();

        GenerationGraph graph = new(options.Generator.Key, options.Seed, options.Layout, options.Materials);
        options.Generator.Build(graph);
        IBaseField field = graph.Compile();

        _files = options.FileSystem ?? new PhysicalFileSystem();
        _directory = WorldDirectory.Open(_files, options.Root);
        LogRecovery();
        try
        {
            _record = ReadRecord(out _oldIdentity);
            StoredSaveVersion = _record.SaveVersion;
            _paletteChanged = _record.Palette.Bind(options.Materials, out MaterialRegistry materials, out IdTranslation ids);
            VoxelWorld world = new(options.Layout, materials, field);
            _persistence = new WorldPersistence(_directory, world, ids, _record.FirstMinY) { GameData = gameData };
            if (options.Codecs is null || options.Codecs.IsFrozen)
            {
                CompleteRecord();
            }
            else
            {
                // Codecs are still open for registration (the server builds the world before modules register).
                // CompleteIdentity compares them once they are frozen, and only then is anything written.
                _identityPending = true;
            }

            if (materials.HasMissing)
            {
                options.Logger?.Warn("The world holds content that the game no longer has. It stays as placeholders: "
                    + string.Join(", ", materials.MissingKeys()) + ".");
            }

            _residency = new RegionResidency(WithoutPinLimit(options.Residency ?? RegionResidencyConfig.Standard()));
            _tickNanos = 1_000_000_000L / options.Simulation.TickRate;
            _activity = new RegionActivity();
            _isResident = IsLoaded; // an edited region must keep simulating
            _isActive = c => _activity.IsActive(WorldLayout.RegionOfChunk(c));

            _voxels = world;
            world.CellEdited += OnCellEdited;
            world.ColumnEdited += OnColumnEdited;
            _sim = new SimulationHost(options.Simulation, world);
            var fluidContext = new FluidContext(world, _isActive, OnFluidChanged, MarkRegionChanged);
            _fluid = options.FluidRule is null ? new FluidSimulator(fluidContext) : options.FluidRule(fluidContext)
                ?? throw new InvalidOperationException("HostedWorldOptions.FluidRule returned null.");
            _persistence.Fluids = _fluid;
            _collision = new VoxelCollisionSource(world, Solids);
            _fluids = new VoxelFluidSource(world, _fluid.Levels);
            _physics = new PhysicsWorld(_collision, _fluids);
            Solids.Changed += OnSolidsChanged;

            _bridge = new ResidencyStorageBridge(_persistence, _residency, world, _directory,
                options.Codecs is null ? null : _sim.Entities, options.Codecs, options.RegionOf, options.Logger)
            {
                RegionChanged = pos => _voxelDirty.Add(pos),
                RegionWritten = OnRegionWritten,
                RegionArrived = OnRegionArrived,
                RegionReleased = OnRegionReleased,
                WritebackStarts = OnWritebackStarts,
                WritebackEnded = OnWritebackEnded,
                BlockOnWrites = options.BlockOnWrites,
            };
            world.CheckRegionEdit = RequireInMemory;
            world.CellWritten = OnCellWritten;
            gameData.Attach(this);
        }
        catch
        {
            _directory.Dispose();
            throw;
        }
    }

    /// <summary>
    /// True when the newest save could not be used and the world opened as the save before it. The files of the lost save are
    /// in the "quarantine" folder of the save directory.
    /// </summary>
    public bool OpenedPreviousSave => _directory.UsedPreviousManifest;

    /// <summary>
    /// <see cref="HostedWorldOptions.SaveVersion"/> of the save that was opened, 0 when none was set. In a new world it is the
    /// current one.
    /// </summary>
    public uint StoredSaveVersion { get; private set; }

    private void LogRecovery()
    {
        if (_directory.UsedPreviousManifest)
        {
            _options.Logger?.Error("The manifest of the world was missing or damaged. The world opened as the save before the last one.");
        }

        if (_directory.QuarantinedFiles + _directory.DiscardedFiles > 0)
        {
            _options.Logger?.Warn("World files without a manifest entry: " + _directory.QuarantinedFiles
                + " moved to the \"quarantine\" folder, " + _directory.DiscardedFiles + " deleted because it was full.");
        }
    }

    /// <summary>The voxel world.</summary>
    public VoxelWorld Voxels => _voxels;

    /// <summary>
    /// A region is in memory: its chunks, entities, fluid levels and the data of the game (<see cref="IRegionData"/>), and the edits
    /// that waited for it are made. Also raised for a region of which nothing is stored. Not raised for a damaged region. Every
    /// call has one <see cref="RegionUnloaded"/> later, unless the world is disposed first. Handlers may edit the region.
    /// </summary>
    public event Action<RegionPos>? RegionLoaded;

    /// <summary>
    /// A region left memory: its edits are on disk and its cells show generated terrain until it is loaded again. Neither
    /// this nor the later load raises <see cref="VoxelWorld.CellEdited"/> or <see cref="VoxelWorld.ColumnEdited"/>, so what was derived from the cells, such as light,
    /// must be forgotten. Handlers must not edit, load or save.
    /// </summary>
    public event Action<RegionPos>? RegionUnloaded;

    /// <summary>
    /// Tells that what <see cref="IRegionData.Write"/> writes for a region has changed, so the next save stores it.
    /// <see cref="IRegionData.Read"/> may call it for the region it reads, for example after it converted an older version.
    /// </summary>
    /// <exception cref="InvalidOperationException">The region is not in memory, so the change would be lost.</exception>
    public void MarkRegionChanged(RegionPos region)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_bridge.MarkedWhileLoading(region)) return;
        RequireInMemory(region, nameof(MarkRegionChanged));
        _voxelDirty.Add(region);
        _bridge.MarkGameDataChanged(region);
    }

    /// <summary>The simulation host. Systems may be added to <see cref="SimulationHost.Scheduler"/> before the first <see cref="Tick"/>.</summary>
    public SimulationHost Simulation => _sim;

    /// <summary>Rigid-body physics world stepped by <see cref="Tick"/>.</summary>
    public PhysicsWorld Physics => _physics;

    /// <summary>
    /// Solid objects that are not made of cells, such as buildings. <see cref="Collision"/> includes them. Empty at first and
    /// never saved: fill it in <see cref="RegionLoaded"/> and empty it in <see cref="RegionUnloaded"/>.
    /// </summary>
    public SolidSet Solids { get; } = new();

    /// <summary>Collision queries over the voxel world and <see cref="Solids"/>.</summary>
    public ICollisionSource Collision => _collision;

    /// <summary>Fluid level queries over the voxel world.</summary>
    public IFluidSource Fluids => _fluids;

    /// <summary>The rule by which fluids move. Its levels back <see cref="Fluids"/>.</summary>
    public IFluidRule FluidRule => _fluid;

    /// <summary><see cref="FluidRule"/> as the simulator of the engine, for example to place a source.</summary>
    /// <exception cref="InvalidOperationException">The world uses another rule, see <see cref="HostedWorldOptions.FluidRule"/>.</exception>
    public FluidSimulator FluidSimulator => _fluid as FluidSimulator
        ?? throw new InvalidOperationException("The fluids of this world follow " + _fluid.GetType().Name + ", not the simulator of the engine.");

    /// <summary>
    /// Writes the regions that currently hold loaded voxel data to <paramref name="output"/>, sorted by X then Z,
    /// without duplicates. Clears <paramref name="output"/> first. Returns the count written.
    /// </summary>
    /// <param name="output">Destination list; cleared and filled.</param>
    public int CopyResidentRegions(List<RegionPos> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return CopyRegions(output, static (self, pos) => self.IsLoaded(pos));
    }

    /// <summary>
    /// Writes the regions that are both loaded and active (simulated) to <paramref name="output"/>, sorted by X then Z,
    /// without duplicates. Clears <paramref name="output"/> first. Returns the count written.
    /// </summary>
    /// <param name="output">Destination list; cleared and filled.</param>
    public int CopyActiveRegions(List<RegionPos> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return CopyRegions(output, static (self, pos) => self._activity.IsActive(pos));
    }

    private int CopyRegions(List<RegionPos> output, Func<HostedWorld, RegionPos, bool> filter)
    {
        output.Clear();
        _chunks.Clear();
        _voxels.CopyChunkPositions(_chunks);
        foreach (ChunkPos chunk in _chunks)
        {
            RegionPos pos = WorldLayout.RegionOfChunk(chunk);
            if (!output.Contains(pos) && filter(this, pos)) output.Add(pos);
        }

        output.Sort(static (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Z.CompareTo(b.Z));
        return output.Count;
    }

    /// <summary>The entity world.</summary>
    public EntityWorld Entities => _sim.Entities;

    /// <summary>
    /// Stored components of loaded entities that no codec of the game knows. They are saved again with their entity. Null
    /// without entity persistence.
    /// </summary>
    public UnknownComponents? UnknownComponents => _bridge.Unknown;

    /// <summary>Regions whose saved data is in memory, with or without edits, including those waiting for their write.</summary>
    public int LoadedRegionCount => _bridge.LoadedCount;

    /// <summary>Regions waiting for writeback.</summary>
    public int PendingWriteback => _bridge.PendingWriteback;

    /// <summary>
    /// Regions with changes in memory that are not on disk yet: edits since the last successful write, edits waiting for
    /// their region to load, and regions the last save failed to write. Quarantined regions are not counted, because they are
    /// never written. An entity-only change counts only after a save failed to write it.
    /// </summary>
    public int UnsavedRegionCount
    {
        get
        {
            int count = 0;
            foreach (RegionPos pos in _voxelDirty)
            {
                if (!_bridge.Quarantined.Contains(pos)) count++;
            }

            foreach (RegionPos pos in _pending.Keys)
            {
                if (!_voxelDirty.Contains(pos) && !_bridge.Quarantined.Contains(pos)) count++;
            }

            foreach (RegionPos pos in _saveFailed)
            {
                if (!_voxelDirty.Contains(pos) && !_pending.ContainsKey(pos) && !_bridge.Quarantined.Contains(pos)) count++;
            }

            foreach (RegionPos pos in _bridge.Unencodable)
            {
                if (!_voxelDirty.Contains(pos) && !_pending.ContainsKey(pos) && !_saveFailed.Contains(pos)
                    && !_bridge.Quarantined.Contains(pos)) count++;
            }

            return count;
        }
    }

    /// <summary>Regions quarantined after a corrupt read. They stay base-only and are never overwritten.</summary>
    public IReadOnlySet<RegionPos> Quarantined => _bridge.Quarantined;

    /// <summary>Sum of parsed byte counts across regions whose load completed.</summary>
    public long LoadedBytes => _residency.TotalReadyBytes();

    /// <summary>
    /// True while the world identity is waiting for the entity codecs to be frozen. Region loads, ticks and saves
    /// throw until <see cref="CompleteIdentity"/> succeeds.
    /// </summary>
    public bool IdentityPending => _identityPending;

    /// <summary>
    /// Compares the component codecs with the stored world once they are frozen, and then makes or upgrades the world on disk.
    /// Idempotent; a no-op when the constructor did it already.
    /// </summary>
    /// <exception cref="InvalidOperationException">The codecs are not frozen, or a world of format 1 was made with others.</exception>
    /// <exception cref="StorageVersionException">A newer version of the game saved the world.</exception>
    public void CompleteIdentity()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_identityPending)
        {
            return;
        }

        if (_options.Codecs is null || !_options.Codecs.IsFrozen)
        {
            throw new InvalidOperationException("Freeze the component codecs before completing the world identity.");
        }

        CompleteRecord();
        _identityPending = false;
    }

    private void RequireIdentity()
    {
        if (_identityPending)
        {
            throw new InvalidOperationException(
                "World identity is not verified yet; call CompleteIdentity after the entity codecs are frozen.");
        }
    }

    /// <summary>Replaces the set of viewer positions (world X, Z) that drive residency and activity.</summary>
    /// <remarks>The positions are copied. Allocates only when the count exceeds every earlier count.</remarks>
    public void SetFocus(IReadOnlyList<Double3> focus)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(focus);
        int count = focus.Count;
        ResizeFocus(count);
        for (int i = 0; i < count; i++)
        {
            _focus[i] = focus[i];
        }

        FillViewers();
    }

    /// <inheritdoc cref="SetFocus(IReadOnlyList{Double3})"/>
    public void SetFocus(Double3[] focus)
    {
        // Without this overload an array binds to the span one, where a null array would read as "no viewers".
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(focus);
        SetFocus(focus.AsSpan());
    }

    /// <inheritdoc cref="SetFocus(IReadOnlyList{Double3})"/>
    public void SetFocus(ReadOnlySpan<Double3> focus)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ResizeFocus(focus.Length);
        focus.CopyTo(_focus);
        FillViewers();
    }

    /// <summary>Sets the viewer count, growing the buffers if needed.</summary>
    private void ResizeFocus(int count)
    {
        if (count > _focus.Length)
        {
            int capacity = Math.Max(count, _focus.Length * 2);
            _focus = new Double3[capacity];
            _viewers = new RegionResidency.Viewer[capacity];
        }

        _focusCount = count;
    }

    /// <summary>Mirrors the focus into the residency viewers at once: a synchronous load before the next Tick reads them.</summary>
    private void FillViewers()
    {
        for (int i = 0; i < _focusCount; i++)
        {
            _viewers[i] = RegionResidency.Viewer.At(_focus[i].X, _focus[i].Z);
        }
    }

    /// <summary>
    /// True when the region holds loaded data (its voxels are authoritative in memory): Resident, Dirty (edited,
    /// not yet saved) or Writeback (being saved). Edits do not make a region non-resident.
    /// </summary>
    /// <param name="pos">Region to query.</param>
    public bool IsRegionResident(RegionPos pos)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RegionResidency.RegionState state = _residency.State(pos);
        return state == RegionResidency.RegionState.Resident
            || state == RegionResidency.RegionState.Dirty
            || (state == RegionResidency.RegionState.Writeback && _bridge.IsInMemory(pos));
    }

    /// <summary>Returns true when the cell's region is resident, loading it synchronously from storage if needed.</summary>
    /// <param name="cell">Cell whose region must be loaded.</param>
    public bool EnsureLoaded(Int3 cell) => EnsureRegionLoaded(WorldLayout.RegionOfCell(cell.X, cell.Z));

    /// <summary>Most regions of one <see cref="EnsureAreaLoaded"/>.</summary>
    public const int MaxAreaRegions = 16;

    /// <summary>
    /// Loads the regions of a rectangle of columns, both corners included, before work that reaches over the border of a region,
    /// such as checking the place for a building. Reads files on this thread.
    /// </summary>
    /// <returns>The first problem, or <see cref="AreaLoad.Loaded"/>.</returns>
    /// <exception cref="ArgumentException">The rectangle is empty or touches more than <see cref="MaxAreaRegions"/> regions.</exception>
    public AreaLoad EnsureAreaLoaded(int minX, int minZ, int maxX, int maxZ)
    {
        if (maxX < minX || maxZ < minZ) throw new ArgumentException("The rectangle is empty.");
        RegionPos first = WorldLayout.RegionOfCell(minX, minZ);
        RegionPos last = WorldLayout.RegionOfCell(maxX, maxZ);
        if ((last.X - first.X + 1L) * (last.Z - first.Z + 1L) > MaxAreaRegions)
        {
            throw new ArgumentException("The rectangle touches more than " + MaxAreaRegions + " regions.");
        }

        for (int z = first.Z; z <= last.Z; z++)
        {
            for (int x = first.X; x <= last.X; x++)
            {
                var pos = new RegionPos(x, z);
                if (!EnsureRegionLoaded(pos)) return _bridge.Quarantined.Contains(pos) ? AreaLoad.Damaged : AreaLoad.NotReadable;
            }
        }

        return AreaLoad.Loaded;
    }

    /// <summary>Loads the cell's region if needed, then sets the cell's block. Equivalent to a raw <see cref="Voxels"/> write.</summary>
    /// <param name="cell">Cell to change.</param>
    /// <param name="state">New block state.</param>
    public void SetBlock(Int3 cell, BlockStateId state)
    {
        EnsureLoaded(cell);
        Voxels.SetBlock(cell, state);
    }

    /// <summary>Loads the cell's region if needed, then sets the cell's terrain and fluid. Equivalent to a raw <see cref="Voxels"/> write.</summary>
    /// <param name="cell">Cell to change.</param>
    /// <param name="material">New terrain material.</param>
    /// <param name="fluid">New fluid material.</param>
    public void SetSpan(Int3 cell, MaterialId material, MaterialId fluid)
    {
        EnsureLoaded(cell);
        Voxels.SetSpan(cell, material, fluid);
    }

    /// <summary>Upper bound on bridge applies spent making one region resident (load, arrive, attach).</summary>
    private const int EnsureMaxApplies = 8;

    /// <summary>Rounds of loading entity targets in one save. Only regions that push each other out of memory need more.</summary>
    private const int MaxTargetPasses = 64;

    /// <summary>
    /// Loads a region from storage synchronously if it is not resident, and pins it so residency keeps it. Resident data is never
    /// replaced by a load. Returns false when the region cannot be made resident (failed or quarantined).
    /// </summary>
    /// <param name="pos">Region to load.</param>
    public bool EnsureRegionLoaded(RegionPos pos)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireIdentity();
        if (_bridge.Quarantined.Contains(pos))
        {
            return false; // logged once, when it was quarantined
        }

        for (int i = 0; i < EnsureMaxApplies; i++)
        {
            if (IsLoaded(pos))
            {
                _residency.Pin(pos, _elapsed);
                return true;
            }

            if (_capturing) throw new InvalidOperationException("No region can be loaded while a save is starting.");
            _residency.Pin(pos, _elapsed);
            _bridge.Apply(_elapsed, _viewers.AsSpan(0, _focusCount));
            ReplayPending(); // also for regions around the viewers that this brought in: no loaded region has edits waiting
            if (_residency.State(pos) == RegionResidency.RegionState.Failed || _bridge.Quarantined.Contains(pos))
            {
                return false;
            }
        }

        return IsLoaded(pos);
    }

    /// <summary>Advances residency, writeback, simulation, fluids and physics by one tick.</summary>
    public void Tick()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireIdentity();
        if (_capturing) throw new InvalidOperationException("The world cannot tick while a save is starting.");
        LoadOverflowedRegions();
        long now = ++_tick;
        UpdateRegions();
        _sim.Step();
        _fluid.Tick(checked((ulong)now), _options.FluidBudget);
        _physics.Step(1.0 / _options.Simulation.TickRate);
        if (IsSaving) AdvanceSave();
    }

    /// <summary>
    /// Call it instead of <see cref="Tick"/> while the world stands: no time passes for systems, fluids and bodies, but regions load around
    /// the viewers, unused ones leave memory and a save goes on.
    /// </summary>
    public void TickPaused()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireIdentity();
        if (_capturing) throw new InvalidOperationException("The world cannot tick while a save is starting.");
        LoadOverflowedRegions();
        UpdateRegions();
        if (IsSaving) AdvanceSave();
    }

    private void UpdateRegions()
    {
        _elapsed += _tickNanos;
        KeepRegionsInUse();
        _bridge.Apply(_elapsed, _viewers.AsSpan(0, _focusCount));
        ReplayPending();
        _activity.Update(_tick, _focus.AsSpan(0, _focusCount), ReadOnlySpan<RegionPos>.Empty, _isResident, _woken, _frozen);
        foreach (RegionWake wake in _woken) _fluid.RegionStarted(wake.Pos);
    }

    /// <summary>Metres around a moving body whose terrain is kept.</summary>
    private const double BodyReach = 16;

    /// <summary>
    /// Restarts the idle time of the regions in memory that simulate near a viewer, although they may lie outside its
    /// interest square, and of those a moving rigid body touches. Loads nothing. Does nothing once memory is almost full:
    /// residency never drops a pinned region, and those that a viewer needs come first.
    /// </summary>
    private void KeepRegionsInUse()
    {
        if (_bridge.LoadedCount > _residency.Config.MaxResident / 4 * 3) return;
        int reach = _activity.Options.KeepRadius;
        for (int i = 0; i < _focusCount; i++)
        {
            RegionPos home = WorldLayout.RegionOfCell(MathX.FloorToInt(_focus[i].X), MathX.FloorToInt(_focus[i].Z));
            KeepLoaded(home.X - reach, home.Z - reach, home.X + reach, home.Z + reach);
        }

        _bodies.Clear();
        _physics.CopyAwakeBodies(_bodies);
        foreach (BodyHandle body in _bodies)
        {
            Double3 at = _physics.GetPosition(body);
            RegionPos first = WorldLayout.RegionOfCell(MathX.FloorToInt(at.X - BodyReach), MathX.FloorToInt(at.Z - BodyReach));
            RegionPos last = WorldLayout.RegionOfCell(MathX.FloorToInt(at.X + BodyReach), MathX.FloorToInt(at.Z + BodyReach));
            KeepLoaded(first.X, first.Z, last.X, last.Z);
        }
    }

    private void KeepLoaded(int x0, int z0, int x1, int z1)
    {
        for (int x = x0; x <= x1; x++)
        {
            for (int z = z0; z <= z1; z++)
            {
                var pos = new RegionPos(x, z);
                if (_bridge.IsInMemory(pos)) _residency.Pin(pos, _elapsed);
            }
        }
    }

    /// <summary>
    /// A host pins a region only while something asks for it. With a limit, a region that is asked for in every tick would
    /// leave memory under its user.
    /// </summary>
    private static RegionResidencyConfig WithoutPinLimit(RegionResidencyConfig c) =>
        new(c.MaxResident, c.IdleNanos, long.MaxValue, c.HalfExtent, c.Margin, c.PrefetchNear, c.PrefetchFar, c.MaxAttach,
            c.MaxHeavyAttach, c.HeavyBytes, c.MaxDetach, c.RegionLimit);

    /// <summary>Flushes all state and releases the world directory lock.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            // A world whose identity was never verified has loaded nothing. Saving would throw and hide the error that led here.
            if (!_identityPending)
            {
                SaveAll();
            }
        }
        catch (Exception ex)
        {
            // Disposal must not throw, whatever fails, or the directory lock would stay. Affected regions keep their previous
            // on-disk state; callers that need the error can call SaveAll explicitly before disposing.
            _options.Logger?.Warn("SaveAll failed during dispose; affected regions keep their previous on-disk state.", ex);
        }
        finally
        {
            _disposed = true;
            _voxels.CellEdited -= OnCellEdited;
            _voxels.ColumnEdited -= OnColumnEdited;
            _voxels.CheckRegionEdit = null;
            _voxels.CellWritten = null;
            _sim.Dispose();
            _directory.Dispose();
        }
    }

    /// <summary>A region was written on its way out of memory and did not change since.</summary>
    private void OnRegionWritten(RegionPos pos)
    {
        _voxelDirty.Remove(pos);
        _saveFailed.Remove(pos);
    }

    /// <summary>
    /// The stored cells replaced the generated ones without an edit event. A body that sleeps there looks at them. When the
    /// region leaves, it sleeps on: it lies where the stored land will be again, not where the generated land is.
    /// </summary>
    private void OnRegionArrived(RegionPos pos)
    {
        _arrived.Add(pos);
        _arrivedFluid.Add(pos);
        var corner = new Double3(pos.X * (double)WorldLayout.RegionCells, _voxels.Layout.MinY, pos.Z * (double)WorldLayout.RegionCells);
        _physics.NotifyChanged(new Aabb(corner, corner + new Double3(WorldLayout.RegionCells, _voxels.Layout.Height, WorldLayout.RegionCells)));
    }

    /// <summary>A region left memory, written or without a difference to its file, so nothing of it is unsaved.</summary>
    private void OnRegionReleased(RegionPos pos)
    {
        _saveFailed.Remove(pos);
        _arrived.Remove(pos);
        _arrivedFluid.Remove(pos);
        _releasing = true;
        try
        {
            RegionUnloaded?.Invoke(pos);
        }
        finally
        {
            _releasing = false;
        }
    }

    /// <summary>Objects that go with their region wake nobody, for the reason given at <see cref="OnRegionArrived"/>.</summary>
    private void OnSolidsChanged(Aabb bounds)
    {
        if (!_releasing) _physics.NotifyChanged(in bounds);
    }

    /// <summary>True when the region's saved chunks are installed (Resident or Dirty).</summary>
    private bool IsLoaded(RegionPos pos)
    {
        RegionResidency.RegionState state = _residency.State(pos);
        return state == RegionResidency.RegionState.Resident || state == RegionResidency.RegionState.Dirty;
    }

    private void RequireInMemory(RegionPos pos, string call)
    {
        if (_bridge.IsInMemory(pos)) return;
        throw new InvalidOperationException(call + " in region " + pos + " would be lost, because the region is not loaded. Call "
            + "HostedWorld.EnsureLoaded or EnsureRegionLoaded first. A damaged region cannot be loaded and takes no such edits.");
    }

    /// <summary>
    /// The written layers of one cell. A layer that no call wrote stays out of the replay: what this session shows there is
    /// generated, not what is stored.
    /// </summary>
    /// <remarks>
    /// <paramref name="Dug"/>: the cell was excavated at some point, so a placeholder that is stored there goes before the rest is
    /// applied. Without it the placeholder stays, as it does in a loaded region.
    /// </remarks>
    private readonly record struct WaitingEdit(MaterialId Terrain, MaterialId Fluid, byte Fill, BlockStateId Block, bool HasSpan, bool HasBlock, bool Dug);

    /// <summary>A level is not in the voxel world, so a change of it alone would not be saved.</summary>
    private void OnFluidChanged(Int3 cell)
    {
        _physics.NotifyChanged(Aabb.Cell(cell));
        RegionPos pos = WorldLayout.RegionOfCell(cell.X, cell.Z);
        if (!_bridge.IsInMemory(pos)) return; // the write of the cell waits for the region
        _voxelDirty.Add(pos);
        _bridge.MarkChanged(pos);
    }

    private void OnCellEdited(Int3 cell)
    {
        OnColumnEdited(cell, 1);
        if (_pending.Count != 0) UpdateWaitingFill(cell);
    }

    /// <summary>
    /// A write to the cell above, or its undoing, can change the fill of a cell without a call of its own. An edit of the cell
    /// that waits for its region must not bring the old fill back.
    /// </summary>
    private void UpdateWaitingFill(Int3 cell)
    {
        if (_replaying || !_pending.TryGetValue(WorldLayout.RegionOfCell(cell.X, cell.Z), out Dictionary<Int3, WaitingEdit>? cells)) return;
        if (cells.TryGetValue(cell, out WaitingEdit edit) && edit.HasSpan) cells[cell] = edit with { Fill = _voxels.TerrainFill(cell) };
    }

    private void OnColumnEdited(Int3 bottom, int count)
    {
        _voxelDirty.Add(WorldLayout.RegionOfCell(bottom.X, bottom.Z));
        _fluid.CellsEdited(bottom, count);
        int around = _voxels.Materials.HasSmooth ? 1 : 0, reach = around * SmoothLand.ReachY; // smooth land around it gets another shape
        _physics.NotifyChanged(new Aabb(
            new Double3(bottom.X - around, bottom.Y - reach, bottom.Z - around),
            new Double3(bottom.X + 1 + around, bottom.Y + count + reach, bottom.Z + 1 + around)));
    }

    /// <summary>
    /// Records a write to a region that is not in memory, also one that changed nothing here: the stored cell may differ.
    /// Runs inside a VoxelWorld write, so it only stores the cell's current value; it never loads or saves.
    /// </summary>
    private void OnCellWritten(Int3 cell, ChunkLayers layers, bool dug)
    {
        RegionPos pos = WorldLayout.RegionOfCell(cell.X, cell.Z);
        if (_replaying || _bridge.IsInMemory(pos) || _bridge.Quarantined.Contains(pos))
        {
            return; // a damaged region is never loaded or written
        }

        _voxelDirty.Add(pos);
        if (!_pending.TryGetValue(pos, out Dictionary<Int3, WaitingEdit>? cells))
        {
            cells = new Dictionary<Int3, WaitingEdit>();
            _pending.Add(pos, cells);
        }

        cells.TryGetValue(cell, out WaitingEdit before);
        CellInfo now = _voxels.Cell(cell);
        cells[cell] = new WaitingEdit(_voxels.TerrainMaterial(cell), now.Fluid, _voxels.TerrainFill(cell), now.Block,
            before.HasSpan || (layers & ChunkLayers.Terrain) != 0,
            before.HasBlock || (layers & ChunkLayers.Blocks) != 0,
            before.Dug || dug);
        if (cells.Count > MaxPendingCellsPerRegion)
        {
            _overflow.Add(pos);
        }
    }

    /// <summary>Replays a region's journal onto its stored chunks, then clears it. No-op if the region is not in memory.</summary>
    private void ReplayRegion(RegionPos pos)
    {
        if (!_pending.TryGetValue(pos, out Dictionary<Int3, WaitingEdit>? cells) || !_bridge.IsInMemory(pos))
        {
            return;
        }

        VoxelWorld world = Voxels;
        _replaying = true;
        try
        {
            foreach ((Int3 cell, WaitingEdit edit) in cells)
            {
                if (edit.Dug && world.IsMissing(cell)) world.Excavate(cell);
                if (edit.HasSpan) world.SetSpan(cell, edit.Terrain, edit.Fluid, edit.Fill);
                if (edit.HasBlock) world.SetBlock(cell, edit.Block);
            }

            // Again for a partly filled cell: until its upper neighbour was replayed, stored land may have lain on it.
            foreach ((Int3 cell, WaitingEdit edit) in cells)
            {
                if (edit.HasSpan && edit.Fill != 0) world.SetSpan(cell, edit.Terrain, edit.Fluid, edit.Fill);
            }
        }
        finally
        {
            _replaying = false;
        }

        _replayed.AddRange(cells.Keys);
        _pending.Remove(pos);
        _overflow.Remove(pos);
        _bridge.MarkChanged(pos); // the edits may be in the chunk already, and then the replay changes nothing
    }

    /// <summary>
    /// Replays the journals of every region that is now in memory. Runs after each Apply, before anything else can edit, so
    /// that no region in memory has edits waiting.
    /// </summary>
    private void ReplayPending()
    {
        if (_pending.Count > 0) ReplayLoadedRegions();
        while (_arrivedFluid.Count > 0)
        {
            RegionPos pos = _arrivedFluid[0];
            _arrivedFluid.RemoveAt(0);
            _fluid.RegionLoaded(pos, _persistence.TakeFluids(pos)); // after the replay, which decides which levels still hold
        }

        foreach (Int3 cell in _replayed) _fluid.CellsEdited(cell, 1); // the fluid beside it was not there during the replay
        _replayed.Clear();
        while (_arrived.Count > 0)
        {
            RegionPos pos = _arrived[0];
            _arrived.RemoveAt(0); // first, because a handler may load another region
            RegionLoaded?.Invoke(pos);
        }
    }

    private void ReplayLoadedRegions()
    {
        _replayScratch.Clear();
        foreach (RegionPos pos in _pending.Keys)
        {
            if (_bridge.IsInMemory(pos))
            {
                _replayScratch.Add(pos);
            }
        }

        for (int i = 0; i < _replayScratch.Count; i++)
        {
            ReplayRegion(_replayScratch[i]);
        }
    }

    /// <summary>Forces a synchronous load of each region whose journal overflowed. Never called from the edit callback.</summary>
    private void LoadOverflowedRegions()
    {
        if (_overflow.Count == 0)
        {
            return;
        }

        _overflowScratch.Clear();
        foreach (RegionPos pos in _overflow)
        {
            _overflowScratch.Add(pos);
        }

        for (int i = 0; i < _overflowScratch.Count; i++)
        {
            EnsureRegionLoaded(_overflowScratch[i]);
        }
    }

    /// <summary>Largest player record accepted by <see cref="TryReadPlayerRecord"/> and <see cref="WritePlayerRecord"/>.</summary>
    public const int MaxPlayerRecordBytes = 64 * 1024;

    /// <summary>
    /// Reads a stored player record. Returns false both for a new player and for a record that cannot be used; a game that
    /// treats them differently calls <see cref="ReadPlayerRecord"/>.
    /// </summary>
    public bool TryReadPlayerRecord(ulong pid, out byte[]? data) => ReadPlayerRecord(pid, out data) == PlayerRecordStatus.Found;

    /// <summary>
    /// Reads a stored player record and tells a new player from one whose record is lost. <paramref name="data"/> is set
    /// only for <see cref="PlayerRecordStatus.Found"/>. A damaged or unreadable record is logged once.
    /// </summary>
    public PlayerRecordStatus ReadPlayerRecord(ulong pid, out byte[]? data)
    {
        if (_stagedPlayers.TryGetValue(pid, out byte[]? staged))
        {
            data = (byte[])staged.Clone();
            return PlayerRecordStatus.Found;
        }

        RegionReadStatus status = CheckPlayerRecord(pid, out data);
        if (status == RegionReadStatus.IoError && _unreadPlayers.Add(pid))
        {
            _options.Logger?.Warn("Player record " + pid.ToString("x16") + " cannot be read right now; it is kept.");
        }
        else if (status is RegionReadStatus.Ok or RegionReadStatus.NotPresent)
        {
            _unreadPlayers.Remove(pid);
            _seenPlayers.Add(pid);
        }

        return status switch
        {
            RegionReadStatus.Ok => PlayerRecordStatus.Found,
            RegionReadStatus.NotPresent => PlayerRecordStatus.Missing,
            RegionReadStatus.IoError => PlayerRecordStatus.Unreadable,
            _ => PlayerRecordStatus.Damaged,
        };
    }

    /// <summary>
    /// Players whose stored record was found damaged since the world was opened. The damaged file is never overwritten:
    /// the next <see cref="WritePlayerRecord"/> first moves it to the "damaged" folder of the save directory.
    /// </summary>
    public IReadOnlySet<ulong> DamagedPlayers => _damagedPlayers;

    /// <summary>
    /// Tells that a record which was read makes no sense to the game. It is treated like a damaged file: the next
    /// <see cref="WritePlayerRecord"/> first puts a copy into the "damaged" folder, and the record stays as it is until then.
    /// </summary>
    /// <param name="pid">Player of the record.</param>
    /// <param name="problem">What is wrong with it, for the log.</param>
    public void MarkPlayerRecordDamaged(ulong pid, string problem)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _damagedPlayers.Add(pid);
        if (_refusedRecords.Add(pid))
        {
            _options.Logger?.Warn("Player record " + pid.ToString("x16") + " cannot be used: " + problem + ". It is copied to the "
                + "\"damaged\" folder when the player is saved again.");
        }
    }

    /// <summary>
    /// Writes a player record and waits until it is on disk. A damaged record, or one that could not be read when
    /// the game asked for it, is kept in the "damaged" folder.
    /// </summary>
    /// <remarks>
    /// This is a commit of its own, apart from <see cref="SaveAll()"/>. A crash between the two leaves the player and the
    /// world at different moments: an item just moved from a chest to a player can then be in both or in neither.
    /// <see cref="StagePlayerRecord"/> stores both together.
    /// </remarks>
    /// <exception cref="ArgumentException">The record is larger than 64 KiB.</exception>
    /// <exception cref="IOException">The write failed, or the stored record cannot be read and so cannot be kept.</exception>
    public void WritePlayerRecord(ulong pid, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxPlayerRecordBytes) throw new ArgumentException("Player record exceeds 64 KiB.", nameof(data));
        KeepUnseenRecord(pid);
        WorldSnapshot snapshot = new();
        snapshot.SetGlobal(PlayerRecordName(pid), data.ToArray());
        _persistence.Commit(snapshot).GetAwaiter().GetResult();
        ForgetStagedPlayerRecord(pid); // it is older
        OnPlayerWritten(pid);
    }

    private void OnPlayerWritten(ulong pid)
    {
        _seenPlayers.Add(pid);
        _unreadPlayers.Remove(pid);
        _refusedRecords.Remove(pid);
    }

    /// <summary>Reads a record and reports damage.</summary>
    private RegionReadStatus CheckPlayerRecord(ulong pid, out byte[]? data)
    {
        RegionReadStatus status = _directory.ReadGlobal(PlayerRecordName(pid), out data);
        if (status == RegionReadStatus.Ok && data!.Length > MaxPlayerRecordBytes)
        {
            data = null;
            status = RegionReadStatus.Corrupt; // no engine writes such a record
        }

        if (status == RegionReadStatus.Corrupt)
        {
            if (_damagedPlayers.Add(pid))
            {
                _options.Logger?.Warn("Player record " + pid.ToString("x16") + " is damaged. Its file is never overwritten; "
                    + "it moves to the \"damaged\" folder when the player is saved again.");
            }
        }

        return status;
    }

    /// <summary>
    /// Copies a stored record that is damaged, or that the game could not read or use, out of the way of a write. Runs before each
    /// write until the write has succeeded.
    /// </summary>
    private void KeepUnseenRecord(ulong pid)
    {
        RegionReadStatus status = CheckPlayerRecord(pid, out _);
        bool unusable = _refusedRecords.Contains(pid);
        bool seen = _seenPlayers.Contains(pid) && !_unreadPlayers.Contains(pid) && !unusable;
        if (status == RegionReadStatus.IoError)
        {
            if (seen) return; // the new file has another name, so a lock on the old one does not matter
            throw new IOException("Player record " + pid.ToString("x16") + " cannot be read right now, so it was not replaced.");
        }

        if (status == RegionReadStatus.NotPresent || (status == RegionReadStatus.Ok && !_unreadPlayers.Contains(pid) && !unusable))
        {
            return;
        }

        string folder = Path.Combine(_options.Root, "damaged");
        if (_directory.GlobalPath(PlayerRecordName(pid)) is string file && _files.FileExists(file))
        {
            byte[] bytes = _files.ReadAllBytes(file);
            _files.CreateDirectory(folder);
            string target = Path.Combine(folder, Path.GetFileName(file));
            for (int copy = 1; _files.FileExists(target) && !bytes.AsSpan().SequenceEqual(_files.ReadAllBytes(target)); copy++)
            {
                target = Path.Combine(folder, Path.GetFileName(file) + "." + copy);
            }

            _files.WriteAllBytesAtomic(target, bytes);

            // Storage names a file by its content and does not write one that exists. Left here, a damaged file would
            // stand in for a new record with the content it once had.
            if (status == RegionReadStatus.Corrupt) _files.Delete(file);
        }
    }

    private static string PlayerRecordName(ulong pid) => "player_" + pid.ToString("x16");

    /// <summary>Reads the world record and compares it with the options. Writes nothing.</summary>
    /// <param name="oldIdentity">The identity file of a world of format 1. Null for others.</param>
    private WorldRecord ReadRecord(out byte[]? oldIdentity)
    {
        oldIdentity = null;
        bool old = _directory.Format == 1;
        RegionReadStatus status = _directory.ReadGlobal(old ? OldIdentityName : WorldRecord.FileName, out byte[]? stored);
        if (status == RegionReadStatus.IoError) throw new IOException("The identity of the world cannot be read right now.");
        if (status == RegionReadStatus.NotPresent)
        {
            if (!_directory.IsEmpty) throw new StorageCorruptException("The data file that identifies the world is missing.");
            return WorldRecord.Create(_options);
        }

        if (stored is null) throw new StorageCorruptException("The data file that identifies the world is damaged.");
        if (!old)
        {
            WorldRecord record = WorldRecord.Decode(stored);
            record.RequireSameWorld(_options);
            return record;
        }

        // The last 8 bytes are a hash of the codecs, which may not be complete yet.
        byte[] expected = EncodeIdentity(_options, 0);
        if (stored.Length != expected.Length || !stored.AsSpan(0, stored.Length - 8).SequenceEqual(expected.AsSpan(0, stored.Length - 8)))
        {
            throw new WorldMismatchException("The world was made with another seed, generator, generator version or height.");
        }

        oldIdentity = stored;
        return WorldRecord.Create(_options);
    }

    /// <summary>
    /// Compares the codecs, then stores the record of a new world or upgrades an old one. Any other change of the record waits
    /// for the next commit, so that opening alone changes no file.
    /// </summary>
    private void CompleteRecord()
    {
        if (_oldIdentity is not null) RequireOldCodecs(_oldIdentity);
        _record.RequireNotNewer(_options);
        bool made = _directory.IsEmpty;
        bool changed = _record.Update(_options) || _paletteChanged;
        if (made) StoredSaveVersion = _record.SaveVersion;
        // Not CurrentFormat: a world without the newer parts stays as it is, and gets the higher number when it needs it.
        bool upgrade = _directory.Format < WorldDirectory.BaseFormat;
        if (!made && !upgrade)
        {
            if (changed) _persistence.Record = _record.Encode();
            return;
        }

        if (!made)
        {
            _options.Logger?.Info("The world has save format " + _directory.Format + ". It is copied to the \"backups\" folder and then upgraded.");
            _directory.Backup(automatic: true, _options.UpgradeProgress);
        }

        WorldSnapshot snapshot = new();
        if (upgrade)
        {
            // Regions stay as they are: the palette was just filled in the order that their numbers have.
            snapshot.RequireFormat(WorldDirectory.BaseFormat);
            snapshot.RetireGlobal(OldIdentityName);
        }

        _persistence.Record = _record.Encode();
        _persistence.Commit(snapshot).GetAwaiter().GetResult();
    }

    /// <summary>Format 1 knows only a hash of all codecs, so none may differ when it is upgraded.</summary>
    private void RequireOldCodecs(byte[] stored)
    {
        // No codecs and an empty registry both store no entity data, so they are the same schema.
        ulong schema = _options.Codecs is { Count: > 0 } codecs ? codecs.SchemaHash : 0;
        if (stored.AsSpan().SequenceEqual(EncodeIdentity(_options, schema))) return;
        if (schema == 0)
        {
            // Older hosts stored the hash of an empty registry instead of 0.
            ComponentCodecRegistry empty = new();
            empty.Freeze();
            if (stored.AsSpan().SequenceEqual(EncodeIdentity(_options, empty.SchemaHash))) return;
        }

        throw new WorldMismatchException("The world has an old save format and was made with other component codecs. Open it once "
            + "with the codecs it was made with; after that they may change.");
    }

    /// <summary>The identity file of format 1.</summary>
    private static byte[] EncodeIdentity(HostedWorldOptions options, ulong schema)
    {
        using ByteWriter writer = new();
        writer.WriteU64(options.Seed);
        writer.WriteString(options.Generator.Key.Name);
        writer.WriteI32(options.Generator.Key.Version);
        writer.WriteI32(options.Layout.MinY);
        writer.WriteI32(options.Layout.MaxY);
        writer.WriteU64(schema);
        return writer.ToArray();
    }
}
