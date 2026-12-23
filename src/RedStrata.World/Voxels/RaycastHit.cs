using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>Result of a voxel ray cast.</summary>
/// <param name="Hit">True when a cell matching the mask was found.</param>
/// <param name="Cell">The hit cell. On a slope the cell that has the top; the point can lie a little above or below it.</param>
/// <param name="Normal">Outward face normal of the entered face, up for the top of land; zero when the ray starts inside the hit cell.</param>
/// <param name="Point">Where the ray meets the cell. It lies on a face up to rounding, so take the cell from <paramref name="Cell"/>.</param>
/// <param name="Distance">Distance along the normalised ray direction from the origin to the entry point.</param>
/// <param name="Material">Effective material of the hit cell.</param>
public readonly record struct RaycastHit(bool Hit, Int3 Cell, Int3 Normal, Double3 Point, double Distance, MaterialId Material)
{
    /// <summary>How much the slope rises along x and z, in 1/256 m per metre. 0 for everything that is no slope.</summary>
    internal short RiseX { get; init; }

    /// <inheritdoc cref="RiseX"/>
    internal short RiseZ { get; init; }

    /// <summary>Unit normal of the surface at the point. On smooth land that of the slope, else <see cref="Normal"/>.</summary>
    public Double3 SurfaceNormal => (RiseX | RiseZ) == 0 ? Normal.ToDouble3() : new Double3(-RiseX, SmoothLand.Unit, -RiseZ).Normalized();

    /// <summary>A miss.</summary>
    public static RaycastHit Miss => default;
}
