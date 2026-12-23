using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics.Queries;

/// <summary>A ray hit against a collision box.</summary>
public readonly struct RayHit
{
    /// <summary>Distance along the normalized ray direction.</summary>
    public readonly double Distance;
    /// <summary>World-space hit point.</summary>
    public readonly Double3 Point;
    /// <summary>Outward normal of the entry face (axis-aligned, unit length).</summary>
    public readonly Double3 Normal;
    /// <summary>The box that was hit.</summary>
    public readonly Aabb Box;

    public RayHit(double distance, Double3 point, Double3 normal, Aabb box)
    {
        Distance = distance;
        Point = point;
        Normal = normal;
        Box = box;
    }
}

/// <summary>
/// Deterministic spatial queries over an <see cref="ICollisionSource"/>.
/// All queries collect candidate boxes into a caller-provided scratch list.
/// Boxes that already contain the ray origin are ignored by <see cref="Raycast"/>.
/// </summary>
public static class SpatialQueries
{
    private const double Margin = 1e-6;

    /// <summary>
    /// Casts a ray and returns the nearest entry against collision boxes within <paramref name="maxDistance"/>.
    /// Returns false for a zero direction, a non-finite input, or no hit.
    /// </summary>
    public static bool Raycast(Double3 origin, Double3 direction, double maxDistance,
        ICollisionSource source, List<Aabb> scratch, out RayHit hit)
    {
        hit = default;
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scratch);
        if (!IsFinite(origin) || !IsFinite(direction) || !double.IsFinite(maxDistance) || maxDistance < 0)
            return false;

        double len = direction.Length;
        if (!(len > 0)) return false;
        Double3 dir = direction / len;
        Double3 end = origin + dir * maxDistance;

        Double3 lo = Double3.Min(origin, end) - new Double3(Margin, Margin, Margin);
        Double3 hi = Double3.Max(origin, end) + new Double3(Margin, Margin, Margin);
        scratch.Clear();
        source.CollectBoxes(new Aabb(lo, hi), scratch);

        bool found = false;
        double bestT = double.PositiveInfinity;
        Double3 bestNormal = default;
        Aabb bestBox = default;

        for (int i = 0; i < scratch.Count; i++)
        {
            Aabb box = scratch[i];
            if (!RayBox.Hits(origin, dir, in box, maxDistance, out double t, out int axis, out int side))
                continue;
            if (t < bestT)
            {
                bestT = t;
                bestNormal = Double3.Zero.With(axis, side);
                bestBox = box;
                found = true;
            }
        }

        if (!found) return false;
        hit = new RayHit(bestT, origin + dir * bestT, bestNormal, bestBox);
        return true;
    }

    /// <summary>Returns true when any collision box strictly overlaps <paramref name="box"/>.</summary>
    public static bool OverlapBox(in Aabb box, ICollisionSource source, List<Aabb> scratch)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scratch);
        scratch.Clear();
        source.CollectBoxes(box.Expand(Margin), scratch);
        for (int i = 0; i < scratch.Count; i++)
        {
            if (scratch[i].Intersects(in box)) return true;
        }
        return false;
    }

    /// <summary>Sweeps <paramref name="box"/> by <paramref name="delta"/>. Same as <see cref="VoxelSweep.Move"/>.</summary>
    public static SweepResult SweepBox(in Aabb box, Double3 delta, ICollisionSource source, List<Aabb> scratch)
        => VoxelSweep.Move(box, delta, source, scratch);

    private static bool IsFinite(Double3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
