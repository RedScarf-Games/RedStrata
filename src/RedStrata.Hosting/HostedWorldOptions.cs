using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Generation;
using RedStrata.World.Regions;

namespace RedStrata.Hosting;

/// <summary>Configuration for <see cref="HostedWorld"/>.</summary>
public sealed record HostedWorldOptions(
    string Root,
    IWorldGenerator Generator,
    ulong Seed,
    WorldLayout Layout,
    MaterialRegistry Materials)
{
    /// <summary>File system used for all world IO. Null selects the physical file system.</summary>
    public IFileSystem? FileSystem { get; init; }

    /// <summary>Component codecs for entity persistence. Null disables entity persistence.</summary>
    public ComponentCodecRegistry? Codecs { get; init; }

    /// <summary>
    /// Maps an entity to the region that owns it. Required when <see cref="Codecs"/> is set. It must not change anything, and
    /// it is called often: for every persistent entity in each save. An entity for which it throws is not saved.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only entities with a <see cref="PersistentId"/> belong to a region. They are stored with it, leave memory with it and
    /// come back with it. An entity without one is never saved, and it stays in memory, over generated terrain, when its
    /// region unloads: the game removes it, for example on <see cref="HostedWorld.RegionUnloaded"/>.
    /// </para>
    /// <para>
    /// Do not give a player a <see cref="PersistentId"/>. A player is stored as a player record; with the id the region would
    /// store the player a second time and bring back that copy without anyone playing it.
    /// </para>
    /// </remarks>
    public Func<EntityWorld, Entity, RegionPos>? RegionOf { get; init; }

    /// <summary>Data that the game keeps for each region and that is saved with it. At most 64 kinds with different keys.</summary>
    public IReadOnlyList<IRegionData> RegionData { get; init; } = [];

    /// <summary>
    /// Which regions stay in memory. Null uses <see cref="RegionResidencyConfig.Standard"/>: a region of 128 x 128 m that
    /// nobody used for 60 seconds is written, if it changed, and unloaded. Time is counted in ticks of
    /// <see cref="Simulation"/>, so it stands still while the world is not ticked. A region is in use while it is inside the
    /// interest square of a viewer, in memory and at most two regions away from a viewer, touched by a rigid body that is not
    /// asleep, or asked for with <see cref="HostedWorld.EnsureLoaded"/>. A region whose write fails stays in memory.
    /// <para>
    /// The saved entities of an unloaded region are destroyed and made again when it returns: keep their
    /// <see cref="PersistentId"/>, not the <see cref="Entity"/>. Cells of an unloaded region read as generated terrain.
    /// <see cref="RegionResidencyConfig.MaxPinNanos"/> has no effect here.
    /// </para>
    /// </summary>
    public RegionResidencyConfig? Residency { get; init; }

    /// <summary>
    /// The standard residency with an interest square that reaches at least <paramref name="metres"/> from a viewer, for a
    /// host whose view is wider than the standard 152 m.
    /// </summary>
    public static RegionResidencyConfig ResidencyFor(double metres)
    {
        RegionResidencyConfig s = RegionResidencyConfig.Standard();
        return new RegionResidencyConfig(s.MaxResident, s.IdleNanos, s.MaxPinNanos, Math.Max(s.HalfExtent, metres - s.Margin),
            s.Margin, s.PrefetchNear, s.PrefetchFar, s.MaxAttach, s.MaxHeavyAttach, s.HeavyBytes, s.MaxDetach, s.RegionLimit);
    }

    /// <summary>
    /// Version of what the game itself stores, such as player records. A world saved with a higher number does not open, so an
    /// older game cannot spoil it. <see cref="HostedWorld.StoredSaveVersion"/> tells the number of the opened save. The next save
    /// stores this one, also when some records were not written again, so a record needs a version of its own as well.
    /// </summary>
    public uint SaveVersion { get; init; }

    /// <summary>
    /// Receives the finished part, 0 to 1, while a world of an older save format is copied before its upgrade. This happens
    /// while the world opens, on the same thread, and takes as long as copying the save directory.
    /// </summary>
    public Action<double>? UpgradeProgress { get; init; }

    /// <summary>Simulation tick settings.</summary>
    public SimulationOptions Simulation { get; init; } = new();

    /// <summary>Fluid cells that may be worked on per tick, at least 1. The <c>budget</c> of <see cref="IFluidRule.Tick"/>.</summary>
    public int FluidBudget { get; init; } = 256;

    /// <summary>
    /// Creates the rule by which the fluids of the world move, once, while the world opens and before a region is loaded. Null:
    /// <see cref="FluidSimulator"/> with the standard <see cref="FluidRules"/>. A rule that saves more than levels is also one of
    /// <see cref="RegionData"/>.
    /// </summary>
    public Func<FluidContext, IFluidRule>? FluidRule { get; init; }

    /// <inheritdoc cref="ResidencyStorageBridge.BlockOnWrites"/>
    internal bool BlockOnWrites { get; init; }

    /// <summary>Logger for host diagnostics. Null disables logging. Payloads are never logged.</summary>
    public Logger? Logger { get; init; }
}
