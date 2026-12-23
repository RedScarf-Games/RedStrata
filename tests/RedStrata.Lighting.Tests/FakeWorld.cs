using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

/// <summary>Voxel source described by a material function. 0 air, 1 rock, 2 torch, 100 half a cell of rock, 101 and 102 the same with object 1 or 2 in it.</summary>
internal sealed class FakeWorld : IVoxelQuery
{
    public Func<int, int, int, ushort> Material;

    public FakeWorld(Func<int, int, int, ushort> material) => Material = material;

    public CellInfo Cell(Int3 cell)
    {
        ushort material = Material(cell.X, cell.Y, cell.Z);
        return material < 100
            ? new CellInfo(new MaterialId(material), default, default, 0)
            : new CellInfo(new MaterialId(1), default, default, material - 100) { Fill = 128 };
    }

    public bool Solid(Int3 cell) => throw new NotSupportedException();
    public TerrainSpan[] ColumnSpans(int x, int z) => throw new NotSupportedException();
    public RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance, MaterialFlags mask) =>
        throw new NotSupportedException();
    public void CollectCollisionBoxes(in Aabb box, List<Aabb> output) => throw new NotSupportedException();

    public static LightProps Props(in CellInfo cell) => cell.Material.Value switch
    {
        1 => new LightProps(0, 15),
        2 => new LightProps(14, 0),
        _ => new LightProps(0, 0),
    };
}
