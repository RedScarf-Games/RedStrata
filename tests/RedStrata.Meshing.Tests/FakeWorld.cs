using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing.Tests;

/// <summary>Minimal voxel source: cells are described by a material id function.</summary>
internal sealed class FakeWorld : IVoxelQuery
{
    private readonly Func<int, int, int, CellInfo> _cell;

    public FakeWorld(Func<int, int, int, ushort> material)
        : this((x, y, z) => new CellInfo(new MaterialId(material(x, y, z)), default, default, 0))
    {
    }

    public FakeWorld(Func<int, int, int, CellInfo> cell) => _cell = cell;

    public CellInfo Cell(Int3 cell) => _cell(cell.X, cell.Y, cell.Z);

    public bool Solid(Int3 cell) => throw new NotSupportedException();
    public TerrainSpan[] ColumnSpans(int x, int z) => throw new NotSupportedException();
    public RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance, MaterialFlags mask) =>
        throw new NotSupportedException();
    public void CollectCollisionBoxes(in Aabb box, List<Aabb> output) => throw new NotSupportedException();

    /// <summary>Material 1 opaque grey, 2 translucent blue, 3 emissive yellow, others invisible.</summary>
    public static VoxelAppearance Resolve(in CellInfo cell)
    {
        ushort v = cell.Material.Value;
        return v switch
        {
            1 => new VoxelAppearance(VoxelRenderMode.Opaque, 1, 2, 3),
            2 => new VoxelAppearance(VoxelRenderMode.Translucent, 4, 4, 4),
            3 => new VoxelAppearance(VoxelRenderMode.Opaque, 5, 5, 5, true),
            6 => new VoxelAppearance(VoxelRenderMode.Cutout, 6, 7, 8),
            7 => new VoxelAppearance(VoxelRenderMode.Cross, 9, 9, 9, false, 3),
            _ => VoxelAppearance.Invisible,
        };
    }
}
