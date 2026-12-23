using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Fluids;

/// <summary>
/// How the fluids of a world move. The host calls it on the thread that owns the world. <see cref="FluidSimulator"/> is the rule
/// of the engine; a game can bring its own, for example one that moves real volumes of water.
/// </summary>
/// <remarks>
/// A rule keeps its state for the regions between <see cref="RegionLoaded"/> and <see cref="RegionUnloaded"/>. The land of any
/// other region is generated, not what is stored, so a rule neither reads nor writes there.
/// <para>
/// What the rest of the engine sees of a fluid are two things. <see cref="Levels"/> is what bodies float in. The fluid layer of the
/// voxel world is what meshes, light, rays and clients see; a rule that wants its fluid there writes it with
/// <see cref="VoxelWorld.SetSpan(Int3, MaterialId, MaterialId, byte)"/>.
/// </para>
/// </remarks>
public interface IFluidRule
{
    /// <summary>
    /// The visible fluid, 1 to 8 eighths of a cell. An entry decides alone what is in its cell, and one of level 0 says that there is
    /// nothing; a cell without an entry is full when its fluid layer in the voxel world is not air. The same object for the whole life
    /// of the rule. Tell every change through <see cref="FluidContext.LevelChanged"/>.
    /// </summary>
    FluidLevelMap Levels { get; }

    /// <summary>
    /// The cells of a column from <paramref name="bottom"/> upwards were edited. Comes from inside the edit, also for the writes of the
    /// rule itself and for regions that are not loaded, so it only takes notes: it writes nothing to the voxel world.
    /// </summary>
    void CellsEdited(Int3 bottom, int count);

    /// <summary>
    /// The stored land of a region is there, with the edits that waited for it. Called once for each region that comes into memory, also
    /// for one that was never saved, before any other call that concerns it and before the host tells the game.
    /// </summary>
    /// <remarks>
    /// The entities of the region are there already, and so is its <c>IRegionData</c>. What the game makes from them is not, such as the
    /// solid objects of buildings: that comes with <c>HostedWorld.RegionLoaded</c>. No <see cref="Tick"/> comes between the two, so a rule for which buildings
    /// are in the way either asks for the entities here or is told by the game in its handler of that event.
    /// </remarks>
    /// <param name="region">The region.</param>
    /// <param name="stored">
    /// What <see cref="CopyRegion"/> gave for the last save, in no particular order; empty when there was nothing. An edit may have
    /// changed a cell since, so check it against the voxel world. The list may come from another rule that the world used before.
    /// </param>
    void RegionLoaded(RegionPos region, IReadOnlyList<StoredFluid> stored);

    /// <summary>
    /// A region starts to simulate: its chunks are active from now on. Fluid that stopped at its border, on either side, may flow on.
    /// A region that stops simulating is not told; ask <see cref="FluidContext.IsActive"/>.
    /// </summary>
    void RegionStarted(RegionPos region);

    /// <summary>
    /// A region left memory and is saved: forget everything about it, its levels included. Its cells are generated ones already. Also
    /// comes, without <see cref="RegionLoaded"/>, for a region whose file turned out to be damaged. Do not read cells or entities here:
    /// what is still there depends on the reason.
    /// </summary>
    /// <remarks>
    /// An object that is also <c>IRegionData</c> of the host hears of the same unload twice: first <c>IRegionData.Unload</c>, then this,
    /// with nothing in between. Clean up in one of them, or so that the second call finds nothing to do.
    /// </remarks>
    void RegionUnloaded(RegionPos region);

    /// <summary>
    /// Appends what has to be saved of a region, in any order. It changes nothing. An entry is left out of the save when the fluid
    /// layer of its cell holds something else, so this suits a rule that writes its fluid there. A rule whose state does not fit
    /// these entries keeps this empty version and saves itself as region data of the host.
    /// </summary>
    void CopyRegion(RegionPos region, List<StoredFluid> into)
    {
    }

    /// <summary>
    /// Advances the fluids by one tick, after the systems of the game and before the bodies. It must depend on nothing but the calls
    /// so far and the voxel world. What does not fit <paramref name="budget"/> waits for a later tick.
    /// </summary>
    /// <param name="tick">Number of the tick, one more than the last time.</param>
    /// <param name="budget">Cells that may be worked on, at least 1.</param>
    void Tick(ulong tick, int budget);
}

/// <summary>What a host gives to an <see cref="IFluidRule"/>. Use it on the thread that owns the world.</summary>
public sealed class FluidContext
{
    /// <summary>Creates a context. A host does this; tests of a rule may do it as well.</summary>
    public FluidContext(VoxelWorld voxels, Func<ChunkPos, bool> isActive, Action<Int3>? levelChanged = null, Action<RegionPos>? regionChanged = null)
    {
        Voxels = voxels ?? throw new ArgumentNullException(nameof(voxels));
        IsActive = isActive ?? throw new ArgumentNullException(nameof(isActive));
        LevelChanged = levelChanged ?? (static _ => { });
        RegionChanged = regionChanged ?? (static _ => { });
    }

    /// <summary>The land.</summary>
    public VoxelWorld Voxels { get; }

    /// <summary>True for a chunk that simulates. Fluid is only moved in such chunks.</summary>
    public Func<ChunkPos, bool> IsActive { get; }

    /// <summary>
    /// Call it after an entry of <see cref="IFluidRule.Levels"/> changed: it wakes the bodies in the cell and has the region saved.
    /// Not for entries that come and go with their region.
    /// </summary>
    public Action<Int3> LevelChanged { get; }

    /// <summary>
    /// Call it after a change that must be saved but shows in no level, such as a little more water in a cell. The region must be
    /// loaded. One call for each tick is enough.
    /// </summary>
    public Action<RegionPos> RegionChanged { get; }
}
