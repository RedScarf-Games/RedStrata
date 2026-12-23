using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Collision;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>Adapts a <see cref="VoxelWorld"/>, and the solid objects in it, to the physics collision query interface.</summary>
public sealed class VoxelCollisionSource : ICollisionSource
{
    private readonly VoxelWorld _world;
    private readonly SolidSet? _solids;

    /// <summary>Creates a collision source over the given voxel world and, when given, a set of solid objects.</summary>
    public VoxelCollisionSource(VoxelWorld world, SolidSet? solids = null)
    {
        _solids = solids;
        _world = world ?? throw new System.ArgumentNullException(nameof(world));
    }

    /// <inheritdoc />
    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        _world.CollectCollisionBoxes(in region, into);
        if (_solids is { Count: > 0 }) _solids.CollectBoxes(in region, into);
    }

    /// <inheritdoc />
    public bool HasSlopes => _world.Materials.HasSmooth;

    /// <inheritdoc />
    public bool TryGround(int x, int z, double y, double down, out GroundTop top)
    {
        if (!_world.TryGetGround(x, z, y, down, out Int3 cell, out LandShape shape))
        {
            top = default;
            return false;
        }

        const double unit = SmoothLand.Unit;
        top = new GroundTop(x, z, cell.Y + (shape.H00 / unit), cell.Y + (shape.H10 / unit), cell.Y + (shape.H01 / unit), cell.Y + (shape.H11 / unit));
        return true;
    }

    /// <inheritdoc />
    public bool CanQueryCells => true;

    /// <inheritdoc />
    public bool IsSolid(Int3 cell)
    {
        CellInfo info = _world.Cell(cell);
        MaterialRegistry materials = _world.Materials;
        return materials.IsSolid(info.Material) || materials.HasCollision(info.Material)
            || (_solids is { Count: > 0 } && _solids.Overlap(Aabb.Cell(cell), default) > 0);
    }
}
