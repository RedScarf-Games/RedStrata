using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Lighting;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Generation;
using RedStrata.World.Regions;

namespace RedStrata.Gameplay;

/// <summary>What a world is and how much of it stays loaded. Seed, layout and generator are fixed by the first save.</summary>
public sealed record GameWorldOptions(string SaveDirectory, ulong Seed, MaterialRegistry Materials, IWorldGenerator Generator)
{
    internal const int MinViewRadius = 2;
    internal const int MaxViewRadius = 32;
    private const int MaxWorkerThreads = 16;
    private const int MaxAutosaveSeconds = 86_400;

    /// <summary>Chunks kept loaded beyond <see cref="ViewRadius"/>, so that a view can mesh its outer ring.</summary>
    private const int LoadMargin = 4;

    /// <summary>Vertical bounds of the world.</summary>
    public WorldLayout Layout { get; init; } = new(-64, 192);

    /// <summary>
    /// Largest view radius in chunks, 2 to 32. It sizes loading and the terrain cache, and is the
    /// <see cref="ColumnStreamer.MaxRadius"/> of <see cref="GameWorld.Columns"/>. A region that nobody used for 60 seconds of
    /// steps is saved, if it changed, and leaves memory with its saved entities; <see cref="HostedWorldOptions.Residency"/>
    /// tells what counts as use.
    /// </summary>
    public int ViewRadius { get; init; } = 8;

    /// <summary>
    /// Threads of <see cref="GameWorld.Jobs"/>, 1 to 16. 0 takes one per processor core and leaves one core for the game. The
    /// number changes how fast terrain appears, never what it is. A host made from <see cref="ToHostedOptions"/> does not use it.
    /// </summary>
    public int WorkerThreads { get; init; }

    /// <summary>Simulation steps per second. Must match how often <see cref="GameWorld.Step(Double3)"/> is called.</summary>
    public int StepsPerSecond { get; init; } = 60;

    /// <summary>
    /// Component codecs of the entities that are saved. Null saves no entities. The set may change between two versions of the
    /// game: the data of a removed codec stays with its entity and comes back with the codec. A server builds its set from its
    /// modules, so register the same codecs there, best through one shared method.
    /// </summary>
    public ComponentCodecRegistry? Codecs { get; init; }

    /// <inheritdoc cref="HostedWorldOptions.RegionData"/>
    public IReadOnlyList<IRegionData> RegionData { get; init; } = [];

    /// <inheritdoc cref="HostedWorldOptions.FluidRule"/>
    public Func<FluidContext, IFluidRule>? FluidRule { get; init; }

    /// <summary>
    /// Fluid cells that may be worked on in one step, at least 1; the rest waits. More lets water spread faster over large areas and
    /// costs more time per step. It is the <c>budget</c> of <see cref="IFluidRule.Tick"/>, for a rule of the game as well.
    /// </summary>
    public int FluidBudget { get; init; } = 256;

    /// <summary>
    /// Region that stores an entity. Required with <see cref="Codecs"/>; a server can derive it from its positions. See
    /// <see cref="HostedWorldOptions.RegionOf"/> for which entities are saved and which stay when a region unloads.
    /// </summary>
    public Func<EntityWorld, Entity, RegionPos>? RegionOf { get; init; }

    /// <summary>
    /// Seconds of steps between two saves that <see cref="GameWorld.Step(Double3)"/> starts by itself, up to a day; 0 turns them
    /// off. A paused game does not step and does not save. The write runs beside the steps. Handle
    /// <see cref="GameWorld.Saving"/> when the game stores players. A host made from <see cref="ToHostedOptions"/> does not use it.
    /// </summary>
    public int AutosaveSeconds { get; init; } = 60;

    /// <inheritdoc cref="HostedWorldOptions.SaveVersion"/>
    public uint SaveVersion { get; init; }

    /// <inheritdoc cref="HostedWorldOptions.UpgradeProgress"/>
    public Action<double>? UpgradeProgress { get; init; }

    /// <summary>File system for the save. Null selects the physical one.</summary>
    public IFileSystem? FileSystem { get; init; }

    /// <summary>
    /// Emission and opacity of a cell, for example <see cref="MaterialLight.FromFlags"/>. Set it when rules read light through
    /// <see cref="GameWorld.Columns"/>. Null: light is off until a view turns it on. A host made from
    /// <see cref="ToHostedOptions"/> does not use it; pass it to <see cref="GameWorld.Attach"/> there.
    /// </summary>
    public LightPropsResolver? Light { get; init; }

    /// <summary>Receives load and save problems. Null disables logging.</summary>
    public Logger? Logger { get; init; }

    /// <summary>
    /// The same world as options for a host, for example <c>GameServerOptions.HostedWorld</c>. Freezes
    /// <see cref="Materials"/> and <see cref="Codecs"/>, as opening the world does.
    /// </summary>
    public HostedWorldOptions ToHostedOptions()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SaveDirectory);
        ArgumentNullException.ThrowIfNull(Materials);
        ArgumentNullException.ThrowIfNull(Generator);
        ArgumentOutOfRangeException.ThrowIfLessThan(ViewRadius, MinViewRadius);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ViewRadius, MaxViewRadius);
        ArgumentOutOfRangeException.ThrowIfNegative(WorkerThreads);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(WorkerThreads, MaxWorkerThreads);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(FluidBudget);
        ArgumentOutOfRangeException.ThrowIfNegative(AutosaveSeconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(AutosaveSeconds, MaxAutosaveSeconds);
        if (Codecs is not null && RegionOf is null)
        {
            throw new ArgumentException("Codecs need RegionOf, which tells the region that stores an entity.", nameof(RegionOf));
        }

        var simulation = new SimulationOptions(StepsPerSecond, Seed: Seed);
        simulation.Validate();

        Materials.Freeze();
        Codecs?.Freeze();
        return new HostedWorldOptions(SaveDirectory, Generator, Seed, Layout, Materials)
        {
            FileSystem = FileSystem,
            Codecs = Codecs,
            RegionOf = RegionOf,
            RegionData = RegionData,
            FluidRule = FluidRule,
            FluidBudget = FluidBudget,
            SaveVersion = SaveVersion,
            UpgradeProgress = UpgradeProgress,
            Logger = Logger,
            Residency = HostedWorldOptions.ResidencyFor((ViewRadius + LoadMargin + 2) * WorldLayout.ChunkSize),
            Simulation = simulation,
        };
    }

    /// <summary>Terrain cache columns: the loaded square plus a quarter for columns that are being replaced.</summary>
    internal int TerrainColumns
    {
        get
        {
            int side = (2 * (ViewRadius + LoadMargin)) + 1;
            return side * side * 5 / 4;
        }
    }
}
