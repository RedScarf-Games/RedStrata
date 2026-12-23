using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>Physical properties of a fluid material used for buoyancy and drag.</summary>
public readonly record struct FluidProperties(double Density, double Viscosity);

/// <summary>
/// Samples fluid surfaces from the voxel world. A cell is filled up to its base Y plus the fraction of
/// <see cref="FluidLevelMap.SourceLevel"/> it holds, and the surface of a full one is that of the same fluid above it, up to
/// <see cref="MaxDepth"/> cells higher. An entry of the fluid rule decides alone; level 0 means no fluid. Without one, a cell is full of fluid when its fluid layer is not air (generated lakes, fluid loaded
/// from a save or written as a span) or its material, terrain or placed block, has <see cref="MaterialFlags.Fluid"/>. The
/// fluid layer goes first, because it says which fluid it is.
/// </summary>
public sealed class VoxelFluidSource : IFluidSource
{
    private static readonly Dictionary<string, FluidProperties> Table = new(StringComparer.Ordinal)
    {
        ["water"] = new FluidProperties(1000.0, 1.0),
        ["lava"] = new FluidProperties(3100.0, 500.0),
    };

    private static readonly FluidProperties DefaultFluid = new(1000.0, 1.0);

    /// <summary>Full cells above a point that are looked at for its surface. A taller body floats as if it ended there.</summary>
    public const int MaxDepth = 32;

    private readonly VoxelWorld _world;
    private readonly FluidLevelMap _levels;

    /// <summary>Creates a fluid source over the world and its fluid level map.</summary>
    public VoxelFluidSource(VoxelWorld world, FluidLevelMap levels)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _levels = levels ?? throw new ArgumentNullException(nameof(levels));
    }

    /// <summary>Returns the properties for a fluid material; unknown materials use water values.</summary>
    public static FluidProperties PropertiesOf(MaterialRegistry materials, MaterialId material)
    {
        if (!materials.Contains(material)) return DefaultFluid;
        return Table.TryGetValue(materials.Material(material).Key, out FluidProperties props) ? props : DefaultFluid;
    }

    /// <inheritdoc />
    public bool Sample(Double3 point, out FluidSample sample)
    {
        Int3 cell = new((int)Math.Floor(point.X), (int)Math.Floor(point.Y), (int)Math.Floor(point.Z));
        sample = default;
        if (!TryGet(cell, out FluidEntry entry)) return false;

        double surfaceY = Top(cell.Y, entry.Level);
        if (point.Y > surfaceY) return false;

        FluidEntry upper = entry;
        for (int i = 1; i <= MaxDepth && upper.Level >= FluidLevelMap.SourceLevel; i++)
        {
            Int3 above = cell + new Int3(0, i, 0);
            if (!TryGet(above, out upper) || upper.Material != entry.Material) break;
            surfaceY = Top(above.Y, upper.Level);
        }

        FluidProperties props = PropertiesOf(_world.Materials, entry.Material);
        sample = new FluidSample(surfaceY, props.Density);
        return true;

        static double Top(int y, int level) => y + ((double)level / FluidLevelMap.SourceLevel);
    }

    private bool TryGet(Int3 cell, out FluidEntry entry)
    {
        if (_levels.TryGet(FluidCells.Key(cell), out entry)) return entry.Level > 0;
        CellInfo info = _world.Cell(cell);
        MaterialId still = info.Fluid;
        if (still.IsAir)
        {
            MaterialRegistry materials = _world.Materials;
            if (!materials.Contains(info.Material) || !materials.IsFluid(info.Material)) return false;
            still = info.Material;
        }

        entry = new FluidEntry(still, FluidLevelMap.SourceLevel);
        return true;
    }
}
