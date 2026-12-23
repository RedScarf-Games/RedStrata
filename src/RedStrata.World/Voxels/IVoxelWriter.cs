using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// Mutating access to the voxel world. Called only from the simulation thread.
/// Every successful mutation stamps the affected chunk layers and marks them in the change journal.
/// A placeholder for removed content (<see cref="IVoxelQuery.IsMissing"/>) is kept: a write that would replace or cover it does
/// nothing, and a whole-column write leaves its cell out. Only <see cref="Excavate"/> removes it.
/// </summary>
public interface IVoxelWriter
{
    /// <summary>Replaces a column's overlay record. Spans must be sorted, non-overlapping and inside the layout; use <see cref="RevertColumn"/> to return to natural terrain.</summary>
    void SetColumn(int x, int z, ReadOnlySpan<TerrainSpan> spans);

    /// <summary>
    /// Sets the terrain material and fluid of one cell, materialising the natural column on first edit. The cell is full
    /// afterwards, also when it was partly filled with the same material.
    /// </summary>
    void SetSpan(Int3 cell, MaterialId material, MaterialId fluid);

    /// <summary>
    /// As <see cref="SetSpan(Int3, MaterialId, MaterialId)"/> with a partly filled cell, see <see cref="TerrainSpan.Fill"/>. The
    /// cell is full when the material is not <see cref="MaterialFlags.Layered"/> or land lies on it.
    /// </summary>
    void SetSpan(Int3 cell, MaterialId material, MaterialId fluid, byte fill);

    /// <summary>Sets or clears (<see cref="BlockStateId.None"/>) the block state of one cell.</summary>
    void SetBlock(Int3 cell, BlockStateId state);

    /// <summary>Removes the block, or the terrain when no block is set. Returns the removed material (air when nothing was removed).</summary>
    MaterialId Excavate(Int3 cell);

    /// <summary>Clears any block at the cell and sets its terrain material to <paramref name="material"/> with air fluid.</summary>
    void Fill(Int3 cell, MaterialId material);

    /// <summary>Frees the column's overlay record, returning the column to natural terrain.</summary>
    void RevertColumn(int x, int z);

    /// <summary>Places an object id in a cell. Returns false when the cell is already occupied.</summary>
    bool AddObject(Int3 cell, int entity);

    /// <summary>Removes an object id from a cell. Returns false when it was not there.</summary>
    bool RemoveObject(Int3 cell, int entity);
}
