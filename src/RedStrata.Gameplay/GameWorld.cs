using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Lighting;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Physics.Collision;
using RedStrata.Simulation;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay;

/// <summary>
/// A voxel world as a game sees it: loading around the players, commands, digging, building and saving. Either opened and
/// ticked by the game (<see cref="Open"/>), or attached to a world that another host ticks, such as a server
/// (<see cref="Attach"/>). Rules written against this type run in both. Main thread only.
/// </summary>
public sealed class GameWorld : IDisposable
{
    /// <summary>Chunks <see cref="LoadArea"/> loads beyond the view radius.</summary>
    private const int LoadAreaMargin = 2;

    /// <summary>View radius assumed for an attached world, whose host decides what stays loaded.</summary>
    private const int AttachedViewRadius = 8;

    /// <summary>
    /// Cells the light solver visits per <see cref="Step(ReadOnlySpan{Double3})"/>. A count and not a time, so that a slow
    /// machine does not fall further behind.
    /// </summary>
    private const int LightVisitsPerStep = 20_000;

    /// <summary>Farthest coordinate accepted, in metres. Beyond it a step is too small for the precision of a double.</summary>
    private const double MaxCoordinate = 1e8;

    /// <summary>Longest ray in metres. A ray that meets nothing walks every cell up to its end.</summary>
    private const double MaxRayDistance = 4096;

    /// <summary>Columns <see cref="FindSpawn"/> tries along X.</summary>
    private const int SpawnColumns = 64;

    private readonly JobScheduler? _jobs;
    private readonly Logger _log;
    private readonly int _loadRadius;
    private readonly List<Aabb> _boxes = new();
    private readonly long _autosaveSteps;
    private long _stepsSinceSave;
    private bool _autosaving;
    private string? _savingError;
    private bool _raisingSaving;
    private bool _playerProblemLogged;
    private bool _disposed;

    private GameWorld(HostedWorld hosted, JobScheduler? jobs, Logger log, int viewRadius, LightPropsResolver? light, int lightRadius,
        long autosaveSteps = 0)
    {
        _autosaveSteps = autosaveSteps;
        Hosted = hosted;
        Collision = new LoadedCollision(hosted);
        _jobs = jobs;
        _log = log;
        _loadRadius = viewRadius + LoadAreaMargin;
        Columns = new ColumnStreamer(hosted.Voxels, jobs, IsColumnLoaded, lightRadius, log);
        if (light is not null) Columns.EnableLight(light);
        hosted.RegionUnloaded += OnRegionUnloaded;
        if (jobs is not null) hosted.Capturing += RaiseSaving; // else the host stores the players
    }

    /// <summary>Opens or creates the world in the save directory. Freezes the materials.</summary>
    /// <exception cref="WorldOpenException">The save is in use, damaged, incompatible or unavailable.</exception>
    /// <exception cref="ArgumentException">An option is wrong.</exception>
    public static GameWorld Open(GameWorldOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        HostedWorld hosted = OpenHost(options.ToHostedOptions());
        JobScheduler? jobs = null;
        try
        {
            jobs = new JobScheduler(options.WorkerThreads == 0 ? JobScheduler.DefaultWorkerCount : options.WorkerThreads, "rs-world");
            hosted.Voxels.EnableTerrainCache(jobs, options.TerrainColumns);
            return new GameWorld(hosted, jobs, options.Logger ?? Logger.None, options.ViewRadius, options.Light, options.ViewRadius,
                (long)options.AutosaveSeconds * options.StepsPerSecond);
        }
        catch
        {
            hosted.Dispose();
            jobs?.Dispose();
            throw;
        }
    }

    private static HostedWorld OpenHost(HostedWorldOptions options)
    {
        try
        {
            return new HostedWorld(options);
        }
        catch (Exception ex) when (WorldOpenException.From(ex) is { } known)
        {
            throw known;
        }
    }

    /// <summary>
    /// Wraps a world that another host owns, ticks and saves. Reads nothing, so it may be called while a server module
    /// registers. <see cref="Step(Double3)"/>, <see cref="Save"/> and <see cref="Jobs"/> throw, and
    /// <see cref="Dispose"/> leaves the host alone.
    /// </summary>
    /// <param name="hosted">The world of the host.</param>
    /// <param name="light">
    /// Turns light on for rules. One system must then call <see cref="ColumnStreamer.SetFocus"/> and
    /// <see cref="ColumnStreamer.PumpVisits"/> of <see cref="Columns"/> in every tick, because nobody calls
    /// <see cref="Step(Double3)"/>. Null: no light.
    /// </param>
    /// <param name="lightRadius">
    /// Chunks around every focus that are lit, 2 to 32. The host must keep that area and one chunk more in memory: a part it
    /// unloaded has no light.
    /// </param>
    public static GameWorld Attach(HostedWorld hosted, LightPropsResolver? light = null, int lightRadius = 4)
    {
        ArgumentNullException.ThrowIfNull(hosted);
        return new GameWorld(hosted, null, Logger.None, AttachedViewRadius, light, lightRadius);
    }

    /// <summary>True when another host owns the world.</summary>
    public bool IsAttached => _jobs is null;

    /// <summary>The host underneath: simulation, entities, physics and player records.</summary>
    public HostedWorld Hosted { get; }

    /// <summary>The cells. Direct writes skip the checks of <see cref="CanEdit"/>.</summary>
    public VoxelWorld Voxels => Hosted.Voxels;

    /// <inheritdoc cref="VoxelWorld.Field"/>
    public IBaseField Field => Hosted.Voxels.Field;

    /// <summary>
    /// Terrain and light around the focuses, shared by rules and the view. <see cref="Step(ReadOnlySpan{Double3})"/> and
    /// <see cref="LoadArea"/> set its focus, and every step solves some light. Rules read
    /// <see cref="ColumnStreamer.TryGetLight"/>; light arrives at a different step on every run, so nothing that another machine
    /// computes again may depend on it.
    /// </summary>
    public ColumnStreamer Columns { get; }

    /// <summary>Worker threads owned by the world and shared with the view.</summary>
    /// <exception cref="InvalidOperationException">The world is attached.</exception>
    public JobScheduler Jobs => _jobs ?? throw Attached(nameof(Jobs));

    /// <summary>Regions whose save file is damaged. They show generated terrain, refuse edits and are never written.</summary>
    public IReadOnlySet<RegionPos> DamagedRegions => Hosted.Quarantined;

    /// <summary>World collision with unloaded columns as walls.</summary>
    internal LoadedCollision Collision { get; }

    /// <summary>
    /// Loads the view radius plus two chunks around a point and returns when it is in memory. A region that cannot be read
    /// right now stays unloaded; stepping near it tries again. Terrain and light of the area follow in the next steps.
    /// </summary>
    public void LoadArea(Double3 center)
    {
        RequirePosition(center, nameof(center));
        if (!IsAttached) Columns.SetFocus(new ReadOnlySpan<Double3>(in center));
        ChunkPos chunk = WorldLayout.ChunkOf(center.FloorToCell());
        RegionPos first = WorldLayout.RegionOfChunk(new ChunkPos(chunk.X - _loadRadius, chunk.Z - _loadRadius));
        RegionPos last = WorldLayout.RegionOfChunk(new ChunkPos(chunk.X + _loadRadius, chunk.Z + _loadRadius));
        for (int x = first.X; x <= last.X; x++)
        {
            for (int z = first.Z; z <= last.Z; z++)
            {
                var region = new RegionPos(x, z);
                if (Hosted.IsRegionResident(region) || Hosted.Quarantined.Contains(region)) continue;
                if (!Hosted.EnsureRegionLoaded(region) && !Hosted.Quarantined.Contains(region))
                {
                    _log.Warn("Region " + region + " cannot be read right now. It stays closed until a retry succeeds.");
                }
            }
        }
    }

    /// <summary>True when the saved data of a chunk column is in memory, or known to be damaged.</summary>
    public bool IsColumnLoaded(int cx, int cz) => Collision.IsLoaded(cx, cz);

    /// <summary>True when the cell is inside the layout, and its region is loaded and not damaged.</summary>
    public bool CanEdit(Int3 cell) =>
        Voxels.Layout.ContainsY(cell.Y) && Hosted.IsRegionResident(WorldLayout.RegionOfCell(cell.X, cell.Z));

    /// <summary>
    /// Feet position on the highest solid surface of column (x, z). If the column is dug empty or cannot be read, the next
    /// columns along X are tried. With no ground at all, the position is above column (x, z) at the top of the world.
    /// Loads the regions it looks at.
    /// </summary>
    public Double3 FindSpawn(int x, int z)
    {
        RequirePosition(new Double3(x, 0, z), nameof(x));
        WorldLayout layout = Voxels.Layout;
        for (int i = 0; i < SpawnColumns; i++)
        {
            int column = x + i;
            var ground = new Int3(column, layout.MinY, z);
            Hosted.EnsureLoaded(ground);
            ChunkPos chunk = WorldLayout.ChunkOf(ground);
            if (!IsColumnLoaded(chunk.X, chunk.Z)) continue;

            // Box tops, not Solid: a partial top cell counts as solid but is lower than one metre.
            _boxes.Clear();
            Hosted.Collision.CollectBoxes(new Aabb(ground.ToDouble3(), new Double3(column + 1.0, layout.MaxY, z + 1.0)), _boxes);
            double top = double.NegativeInfinity;
            foreach (Aabb box in _boxes) top = Math.Max(top, box.Max.Y);
            if (Hosted.Collision.TryGround(column, z, top, 1, out GroundTop slope)) top = Math.Max(top, slope.HeightAt(column + 0.5, z + 0.5));
            if (top > layout.MinY) return new Double3(column + 0.5, top, z + 0.5);
        }

        return new Double3(x + 0.5, layout.MaxY, z + 0.5);
    }

    /// <summary>
    /// Creates a mover for one kind of body, such as a mob or a dropped item. Columns that are not loaded are walls, and a
    /// body inside one holds still.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A setting is out of range.</exception>
    public BodyMover CreateMover(BodySettings settings) => new(settings, Collision, Hosted.Fluids);

    /// <summary>Runs one tick and keeps the area around <paramref name="focus"/> loaded.</summary>
    /// <exception cref="InvalidOperationException">The world is attached.</exception>
    public void Step(Double3 focus) => Step(new ReadOnlySpan<Double3>(in focus));

    /// <summary>Runs one tick and keeps the area around every focus loaded. With no focus the simulation still runs.</summary>
    /// <exception cref="InvalidOperationException">The world is attached.</exception>
    public void Step(ReadOnlySpan<Double3> focuses)
    {
        if (IsAttached) throw Attached(nameof(Step));
        foreach (Double3 focus in focuses) RequirePosition(focus, nameof(focuses));
        Hosted.SetFocus(focuses);
        Columns.SetFocus(focuses);
        Hosted.Tick();
        Columns.PumpVisits(LightVisitsPerStep);
        Autosave();
    }

    /// <summary>
    /// Queues a command for the next step. Rules read it with <see cref="IntentHub.Accepted{T}"/> and see
    /// <paramref name="player"/> in <see cref="IntentHub.AcceptedSources{T}"/>.
    /// </summary>
    /// <param name="command">Command of a type registered with <see cref="IntentHub.Register{T}"/>.</param>
    /// <param name="player">Small number from the game's own map of players.</param>
    /// <exception cref="InvalidOperationException">The command type is not registered.</exception>
    public void Submit<T>(in T command, int player = 0) where T : unmanaged, IIntent =>
        Hosted.Simulation.Intents.Submit(in command, Hosted.Simulation.Clock.TickNumber, player);

    /// <summary>
    /// First solid block along a ray. The distance is limited to 4096 m. Misses when an argument is not a number or the
    /// origin is more than 1e8 m away, so values from a network command are safe.
    /// </summary>
    public RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance) =>
        IsPosition(origin) && maxDistance >= 0
            ? Voxels.Raycast(origin, direction, Math.Min(maxDistance, MaxRayDistance), MaterialFlags.Solid)
            : RaycastHit.Miss;

    /// <summary>
    /// First thing along a ray, land or an object of <see cref="HostedWorld.Solids"/>; the object when both are at the same
    /// distance. The limits of <see cref="Raycast"/> apply. An object that holds the origin is not hit.
    /// </summary>
    public PickHit Pick(Double3 origin, Double3 direction, double maxDistance)
    {
        RaycastHit land = Raycast(origin, direction, maxDistance);
        if (Hosted.Solids.Count > 0 && IsPosition(origin) && maxDistance >= 0
            && Hosted.Solids.TryRaycast(origin, direction, land.Hit ? land.Distance : Math.Min(maxDistance, MaxRayDistance), out SolidHit solid))
        {
            return new PickHit(solid.Point, solid.Normal, solid.Distance, RaycastHit.Miss, solid);
        }

        return land.Hit ? new PickHit(land.Point, land.Normal, land.Distance, land, default) : default;
    }

    /// <summary>
    /// Removes the block that was hit. For whole-block terrain: a partial height is not kept. Refused when nothing was hit,
    /// the block is already gone, the cell cannot be edited, or it lies in the bottom layer, which stays so that nobody
    /// falls out of the world. A block that the game no longer has can be dug too; <paramref name="removed"/> is air then.
    /// </summary>
    public bool TryDig(in RaycastHit hit, out MaterialId removed)
    {
        removed = MaterialId.Air;
        if (!hit.Hit || hit.Cell.Y <= Voxels.Layout.MinY || !CanEdit(hit.Cell)) return false;
        CellInfo cell = Voxels.Cell(hit.Cell);
        if (cell.ObjectId != 0 || !Voxels.Materials.IsSolid(cell.Material)) return false;
        removed = Voxels.Excavate(hit.Cell);
        if (Voxels.Materials.IsMissing(removed)) removed = MaterialId.Air;
        return true;
    }

    /// <summary>
    /// Places a block against the face that was hit. For whole-block terrain. Refused when nothing was hit, the cell is
    /// occupied, also by a part of an object of <see cref="HostedWorld.Solids"/>, cannot be edited, lies in the bottom layer or touches <paramref name="keepClear"/>, or
    /// <paramref name="block"/> is air, a fluid or unknown.
    /// </summary>
    /// <param name="hit">Result of <see cref="Raycast"/>.</param>
    /// <param name="block">Block to place.</param>
    /// <param name="keepClear">Usually <see cref="Player.Body"/>.</param>
    public bool TryBuild(in RaycastHit hit, MaterialId block, in Aabb keepClear)
    {
        if (!hit.Hit || hit.Normal == default) return false;
        MaterialRegistry materials = Voxels.Materials;
        if (block.IsAir || !materials.Contains(block) || materials.IsFluid(block)) return false;
        Int3 cell = hit.Cell + hit.Normal;
        if (cell.Y <= Voxels.Layout.MinY || !CanEdit(cell)) return false;
        if (Aabb.Cell(cell).Intersects(in keepClear) || Voxels.Solid(cell) || Voxels.IsMissing(cell)) return false;
        if (Hosted.Solids.Count > 0 && Hosted.Solids.Overlap(Aabb.Cell(cell), default) > 0) return false;
        Voxels.Fill(cell, block);
        return true;
    }

    /// <inheritdoc cref="HostedWorld.StoredSaveVersion"/>
    public uint StoredSaveVersion => Hosted.StoredSaveVersion;

    /// <summary>
    /// True when the newest save was lost and the world opened as the save before it. Tell the player. See
    /// <see cref="HostedWorld.OpenedPreviousSave"/>.
    /// </summary>
    public bool OpenedPreviousSave => Hosted.OpenedPreviousSave;

    /// <summary>
    /// Raised before the world is copied for the disk: by a save that <see cref="Step(ReadOnlySpan{Double3})"/> starts, by
    /// <see cref="Save"/> and <see cref="Dispose"/>, and when changed regions leave memory. Not on an attached world. Pass the records of the players to <see cref="HostedWorld.StagePlayerRecord"/> of
    /// <see cref="Hosted"/> here. They are stored in one commit with the world, so that after a crash an item is not both in a
    /// chest and in a pocket. The handler must not load regions, step or save. An exception is reported as an error of the save, and the world is saved all the same.
    /// </summary>
    public event Action? Saving;

    /// <summary>
    /// Outcome of the last save that ended, also of one that <see cref="Step(ReadOnlySpan{Double3})"/> started. Default before
    /// the first. A failed save is tried again by the next one; a game may tell the player.
    /// </summary>
    public SaveReport LastSave { get; private set; }

    /// <summary>
    /// Steps since a save last started, by itself or with <see cref="Save"/>, or since the world opened. Also counts when
    /// <see cref="GameWorldOptions.AutosaveSeconds"/> is 0, so a game can save at moments of its own. A save that failed counts as
    /// well; see <see cref="LastSave"/>. Stays 0 on an attached world.
    /// </summary>
    public long StepsSinceSave => _stepsSinceSave;

    /// <summary>
    /// Writes every change to disk and waits for it. For a pause, the way to the menu and a suspended app
    /// (<c>GameApp.OnSuspend</c>), where no step follows. Reports errors, also those of the game's codecs, instead of throwing;
    /// the changes stay in memory then.
    /// </summary>
    /// <exception cref="InvalidOperationException">The world is attached, or <see cref="Saving"/> is being raised.</exception>
    public SaveReport Save()
    {
        if (IsAttached) throw Attached(nameof(Save));
        if (_raisingSaving) throw new InvalidOperationException("A save is already starting.");
        _stepsSinceSave = 0;
        _autosaving = false;
        _savingError = null;
        try
        {
            Hosted.SaveAll();
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            LogPlayerProblem();
            return LastSave = new SaveReport(0, Hosted.UnsavedRegionCount, Join(Join(_savingError, ex.Message), Hosted.PlayerSaveProblem));
        }

        string? error = _savingError;
        int unsaved = Hosted.UnsavedRegionCount;
        if (unsaved > 0) error = Join(error, "Not written: " + Hosted.SaveProblem + ".");
        LogPlayerProblem();
        return LastSave = new SaveReport(Hosted.LastSaveStagedRegionCount, unsaved, Join(error, Hosted.PlayerSaveProblem));
    }

    /// <summary>Starts a save when it is time, and takes note of the outcome in a later step.</summary>
    private void Autosave()
    {
        if (_autosaving && !Hosted.IsSaving)
        {
            _autosaving = false;
            string? held = Hosted.SaveProblem is { } problem ? "Not written: " + problem + "." : null;
            string? error = Join(Join(_savingError, Hosted.SaveError?.Message ?? held), Hosted.PlayerSaveProblem);
            LogPlayerProblem();
            // Without an error, unsaved regions are changes made since the save started.
            LastSave = new SaveReport(Hosted.LastSaveStagedRegionCount, error is null ? 0 : Hosted.UnsavedRegionCount, error);
        }

        _stepsSinceSave++;
        if (_autosaveSteps == 0 || _stepsSinceSave < _autosaveSteps || _autosaving) return;
        _stepsSinceSave = 0;
        _autosaving = true;
        _savingError = null;
        Hosted.BeginSave();
    }

    private void RaiseSaving()
    {
        _raisingSaving = true;
        _savingError = null;
        try
        {
            Saving?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("The game could not prepare a save. The world is saved without it.", ex);
            _savingError = ex.Message;
        }
        finally
        {
            _raisingSaving = false;
        }
    }

    /// <summary>Logged once until all are written. The host logs problems of regions.</summary>
    private void LogPlayerProblem()
    {
        string? problem = Hosted.PlayerSaveProblem;
        if (problem is not null && !_playerProblemLogged) _log.Error(problem + ". Every save tries again.");
        _playerProblemLogged = problem is not null;
    }

    private static string? Join(string? first, string? second) => first is null ? second : second is null ? first : first + " " + second;

    /// <summary>
    /// Saves, logs a failure, and releases the workers and the lock on the save directory. Dispose the view first. Of an attached
    /// world only <see cref="Columns"/> is released.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hosted.RegionUnloaded -= OnRegionUnloaded;
        if (IsAttached)
        {
            Columns.Dispose();
            return;
        }

        try
        {
            Save();
        }
        finally
        {
            // Threads and the lock go in any case.
            try
            {
                Columns.Dispose();
                Voxels.Terrain?.Dispose();
                Hosted.Capturing -= RaiseSaving;
                Hosted.Dispose(); // tries a failed save once more
                if (Hosted.UnsavedRegionCount > 0)
                {
                    _log.Error("The world was closed with " + Hosted.UnsavedRegionCount + " region(s) not saved.");
                }
                if (Hosted.StagedPlayerCount > 0)
                {
                    _log.Error("The world was closed with " + Hosted.StagedPlayerCount + " player record(s) not saved.");
                }
            }
            finally
            {
                _jobs!.Dispose();
            }
        }
    }

    /// <summary>Light and meshes of a region that left memory may come from edits that its cells do not show now.</summary>
    private void OnRegionUnloaded(RegionPos region)
    {
        int firstX = region.X * WorldLayout.RegionChunks;
        int firstZ = region.Z * WorldLayout.RegionChunks;
        for (int cz = firstZ; cz < firstZ + WorldLayout.RegionChunks; cz++)
        {
            for (int cx = firstX; cx < firstX + WorldLayout.RegionChunks; cx++) Columns.InvalidateColumn(cx, cz);
        }
    }

    private static bool IsPosition(Double3 point) =>
        Math.Abs(point.X) <= MaxCoordinate && Math.Abs(point.Y) <= MaxCoordinate && Math.Abs(point.Z) <= MaxCoordinate;

    /// <summary>Throws for a position that is not a number or too far away to simulate.</summary>
    internal static void RequirePosition(Double3 point, string name)
    {
        if (!IsPosition(point))
        {
            throw new ArgumentException("The position must be finite and within 1e8 m of the origin.", name);
        }
    }

    private static InvalidOperationException Attached(string member) =>
        new(member + " is not available on an attached world; its host owns it.");
}
