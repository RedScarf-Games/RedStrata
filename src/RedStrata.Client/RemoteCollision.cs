using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Collision;
using RedStrata.Replication.Chunks;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Client;

/// <summary>Collision of the streamed world. A chunk that did not arrive is a wall, so nobody walks into land that may look different.</summary>
internal sealed class RemoteCollision(VoxelWorld world, ChunkReceiver chunks, SolidSet solids) : ICollisionSource
{
    /// <summary>Half the height of a wall, far more than any world has.</summary>
    private const double WallExtent = 1e6;

    /// <inheritdoc />
    public bool CanQueryCells => true;

    /// <inheritdoc />
    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        world.CollectCollisionBoxes(in region, into);
        if (solids.Count > 0) solids.CollectBoxes(in region, into);
        region.CellRange(out Int3 low, out Int3 high);
        ChunkPos first = WorldLayout.ChunkOf(low);
        ChunkPos last = WorldLayout.ChunkOf(high);
        for (int cx = first.X; cx <= last.X; cx++)
        {
            for (int cz = first.Z; cz <= last.Z; cz++)
            {
                if (chunks.Holds(new ChunkPos(cx, cz))) continue;
                double x = cx * (double)WorldLayout.ChunkSize;
                double z = cz * (double)WorldLayout.ChunkSize;
                into.Add(new Aabb(new Double3(x, -WallExtent, z), new Double3(x + WorldLayout.ChunkSize, WallExtent, z + WorldLayout.ChunkSize)));
            }
        }
    }

    /// <inheritdoc />
    public bool HasSlopes => world.Materials.HasSmooth;

    /// <inheritdoc />
    public bool TryGround(int x, int z, double y, double down, out GroundTop top)
    {
        if (!chunks.Holds(WorldLayout.ChunkOf(x, z)) || !world.TryGetGround(x, z, y, down, out Int3 cell, out LandShape shape))
        {
            top = default;
            return false;
        }

        const double unit = SmoothLand.Unit;
        top = new GroundTop(x, z, cell.Y + (shape.H00 / unit), cell.Y + (shape.H10 / unit), cell.Y + (shape.H01 / unit), cell.Y + (shape.H11 / unit));
        return true;
    }

    /// <inheritdoc />
    public bool IsSolid(Int3 cell)
    {
        if (!chunks.Holds(WorldLayout.ChunkOf(cell))) return true;
        CellInfo info = world.Cell(cell);
        MaterialRegistry materials = world.Materials;
        return materials.IsSolid(info.Material) || materials.HasCollision(info.Material)
            || (solids.Count > 0 && solids.Overlap(Aabb.Cell(cell), default) > 0);
    }
}
