using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay;

/// <summary>Result of <see cref="GameWorld.Pick"/>. The default value is a miss.</summary>
/// <param name="Point">Point that was hit.</param>
/// <param name="Normal">Side that was hit, pointing outwards. Zero when the ray begins inside land.</param>
/// <param name="Distance">Metres from the origin.</param>
/// <param name="Land">The land when it was hit, for <see cref="GameWorld.TryDig"/> and <see cref="GameWorld.TryBuild"/>, else a miss.</param>
/// <param name="Solid">The object when one was hit, else a miss.</param>
public readonly record struct PickHit(Double3 Point, Int3 Normal, double Distance, RaycastHit Land, SolidHit Solid)
{
    /// <summary>True when anything was hit.</summary>
    public bool Hit => Land.Hit || Solid.Id != 0;

    /// <summary>Unit normal of what was hit. On smooth land that of the slope, else <see cref="Normal"/>.</summary>
    public Double3 SurfaceNormal => Land.Hit ? Land.SurfaceNormal : Normal.ToDouble3();

    /// <summary>True when an object was hit.</summary>
    public bool IsSolid => Solid.Id != 0;
}
