using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// Read access to the layered voxel world. Owned by the simulation thread: implementations are
/// not safe for concurrent use. Other threads must query an immutable <see cref="SnapshotSet"/> instead.
/// </summary>
public interface IVoxelQuery
{
    /// <summary>Resolves one cell. Cells outside the layout vertical range are air.</summary>
    CellInfo Cell(Int3 cell);

    /// <summary>
    /// Terrain material of a cell, also under a block; <see cref="CellInfo.Material"/> is the block's then. Use this to write
    /// terrain back with <see cref="IVoxelWriter.SetSpan(Int3, MaterialId, MaterialId, byte)"/>. Air outside the vertical range.
    /// </summary>
    MaterialId TerrainMaterial(Int3 cell)
    {
        foreach (TerrainSpan span in ColumnSpans(cell.X, cell.Z))
        {
            if (cell.Y >= span.Bottom && cell.Y < span.Top) return span.Material;
        }

        return MaterialId.Air;
    }

    /// <summary>
    /// Height of the terrain in a cell in 1/256 m, 0 for a full cell or none; also under a block, where <see cref="CellInfo.Fill"/>
    /// is 0. See <see cref="TerrainSpan.Fill"/>.
    /// </summary>
    byte TerrainFill(Int3 cell)
    {
        foreach (TerrainSpan span in ColumnSpans(cell.X, cell.Z))
        {
            if (cell.Y == span.Top - 1) return span.Fill;
        }

        return 0;
    }

    /// <summary>
    /// True when the cell holds a placeholder: terrain, fluid or a block whose key the game no longer registers. Only
    /// <see cref="IVoxelWriter.Excavate"/> removes it; every other write leaves such a cell as it is.
    /// </summary>
    bool IsMissing(Int3 cell) => false;

    /// <summary>True when the effective material of the cell has the Solid flag.</summary>
    bool Solid(Int3 cell);

    /// <summary>Resolved vertical spans of a column, bottom to top. Uncovered heights are air.</summary>
    TerrainSpan[] ColumnSpans(int x, int z);

    /// <summary>
    /// Amanatides-Woo grid walk. The direction is normalised; a zero direction misses.
    /// The walk stops after <paramref name="maxDistance"/>, which must be finite and non-negative.
    /// In a partly filled cell (<see cref="CellInfo.Fill"/>) only the filled part is hit; the ray goes on when it passes above.
    /// Smooth land is hit on the triangles of <see cref="LandShape"/>.
    /// </summary>
    RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance, MaterialFlags mask);

    /// <summary>
    /// Appends a box for each cell overlapping <paramref name="box"/> whose material has the Collision flag.
    /// The box of a partly filled cell (<see cref="CellInfo.Fill"/>) ends at its real height, that of a smooth top at its lowest
    /// corner; <see cref="VoxelWorld.TryGetGround"/> gives the slope above it.
    /// </summary>
    void CollectCollisionBoxes(in Aabb box, List<Aabb> output);
}
