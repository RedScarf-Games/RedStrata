using System;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>Light behaviour of a cell: emission (0..15) and opacity (0..15, 15 blocks all light).</summary>
public readonly record struct LightProps(byte Emission, byte Opacity)
{
    /// <summary>
    /// What the solver takes for a cell: both values at most 15, and no opacity in a cell that land fills only partly, so that
    /// light reaches the sides of steps and the gap under a wall. An object there counts as it would without the land.
    /// </summary>
    internal static LightProps Of(LightPropsResolver resolve, in CellInfo cell)
    {
        LightProps p = resolve(in cell);
        int opacity = p.Opacity;
        if (cell.Fill != 0)
        {
            opacity = cell.ObjectId == 0 ? 0 : resolve(cell with { Material = default, Fill = 0 }).Opacity;
        }

        return new LightProps(Math.Min(p.Emission, (byte)15), (byte)Math.Min(opacity, 15));
    }
}

/// <summary>Resolves the light properties of a cell.</summary>
public delegate LightProps LightPropsResolver(in CellInfo cell);

/// <summary>Sizing of a <see cref="VoxelLightField"/>.</summary>
/// <param name="MaxColumns">Maximum resident columns; requests beyond it are ignored.</param>
/// <param name="QueueCapacity">Entries of each preallocated propagation queue; overflow re-solves the affected column.</param>
public sealed record LightSettings(int MaxColumns = 2048, int QueueCapacity = 1 << 18);
