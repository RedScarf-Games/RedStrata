using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Collision;

/// <summary>Outcome of an axis-separated box sweep.</summary>
public readonly struct SweepResult
{
    public readonly Double3 Moved;
    public readonly bool HitX;
    public readonly bool HitY;
    public readonly bool HitZ;

    public SweepResult(Double3 moved, bool hitX, bool hitY, bool hitZ)
    {
        Moved = moved;
        HitX = hitX;
        HitY = hitY;
        HitZ = hitZ;
    }

    public bool Blocked => HitX || HitY || HitZ;
}

/// <summary>
/// Deterministic axis-separated AABB sweep against an <see cref="ICollisionSource"/>.
/// Axes are resolved in the order Y, X, Z. Each axis is sub-stepped at half the smallest
/// box extent, and each sub-step is resolved analytically against the collected obstacles.
/// Doubles only, no allocations beyond growth of the caller's scratch list.
/// </summary>
public static class VoxelSweep
{
    /// <summary>Gap left between a blocked box and its obstacle.</summary>
    public const double Skin = 1e-7;

    /// <summary>
    /// Farthest way along one axis in one sweep, in metres. The time of a sweep grows with its length, so a speed that is wrong, or
    /// comes from a hostile peer, must not stall the caller.
    /// </summary>
    public const double MaxDistance = 1024;

    private const double Touch = 1e-9;
    private const double RegionMargin = 1e-6;
    private static readonly int[] AxisOrder = { 1, 0, 2 };

    public static SweepResult Move(in Aabb box, Double3 delta, ICollisionSource source, List<Aabb> scratch)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scratch);
        return Run(in box, delta, source, scratch, default);
    }

    /// <summary>The same sweep among boxes that were collected before. They must be all that the way can touch.</summary>
    internal static SweepResult MoveAmong(in Aabb box, Double3 delta, ReadOnlySpan<Aabb> obstacles) => Run(in box, delta, null, null, obstacles);

    private static SweepResult Run(in Aabb box, Double3 delta, ICollisionSource? source, List<Aabb>? scratch, ReadOnlySpan<Aabb> obstacles)
    {
        if (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y) || !double.IsFinite(delta.Z))
            throw new ArgumentOutOfRangeException(nameof(delta));

        Double3 size = box.Size;
        double step = Math.Min(size.X, Math.Min(size.Y, size.Z)) * 0.5;
        if (!(step > 0)) throw new ArgumentException("Box must have positive extent.", nameof(box));

        Aabb current = box;
        double mx = 0, my = 0, mz = 0;
        bool hitX = false, hitY = false, hitZ = false;

        for (int i = 0; i < AxisOrder.Length; i++)
        {
            int axis = AxisOrder[i];
            double d = Math.Clamp(Get(delta, axis), -MaxDistance, MaxDistance);
            if (d == 0) continue;

            int sign = d > 0 ? 1 : -1;
            double remaining = Math.Abs(d);
            double traveled = 0;
            bool blocked = false;

            if (source is not null)
            {
                scratch!.Clear();
                source.CollectBoxes(current.Sweep(Axis(axis, d)).Expand(RegionMargin), scratch);
                obstacles = CollectionsMarshal.AsSpan(scratch);
            }

            while (remaining > 0)
            {
                double chunk = Math.Min(remaining, step);
                double allowed = Allowed(current, axis, sign, chunk, obstacles);
                if (allowed < chunk)
                {
                    current = current.Offset(Axis(axis, sign * allowed));
                    traveled += allowed;
                    blocked = true;
                    break;
                }
                current = current.Offset(Axis(axis, sign * chunk));
                traveled += chunk;
                remaining -= chunk;
            }

            double component = sign * traveled;
            switch (axis)
            {
                case 0: mx = component; hitX = blocked; break;
                case 1: my = component; hitY = blocked; break;
                default: mz = component; hitZ = blocked; break;
            }
        }

        return new SweepResult(new Double3(mx, my, mz), hitX, hitY, hitZ);
    }

    private static double Allowed(Aabb current, int axis, int sign, double chunk, ReadOnlySpan<Aabb> obstacles)
    {
        int u = (axis + 1) % 3;
        int v = (axis + 2) % 3;
        double loU = Get(current.Min, u), hiU = Get(current.Max, u);
        double loV = Get(current.Min, v), hiV = Get(current.Max, v);
        double loA = Get(current.Min, axis), hiA = Get(current.Max, axis);

        double best = chunk;
        for (int i = 0; i < obstacles.Length; i++)
        {
            Aabb o = obstacles[i];
            if (!(Get(o.Min, u) < hiU - Touch && Get(o.Max, u) > loU + Touch)) continue;
            if (!(Get(o.Min, v) < hiV - Touch && Get(o.Max, v) > loV + Touch)) continue;

            double gap = sign > 0 ? Get(o.Min, axis) - hiA : loA - Get(o.Max, axis);
            if (gap < -Touch) continue; // behind the box or already overlapping
            if (gap >= chunk) continue;

            double limit = Math.Max(0, gap - Skin);
            if (limit < best) best = limit;
        }
        return best;
    }

    internal static double Get(Double3 v, int axis) => axis switch
    {
        0 => v.X,
        1 => v.Y,
        _ => v.Z,
    };

    internal static Double3 Axis(int axis, double value) => axis switch
    {
        0 => new Double3(value, 0, 0),
        1 => new Double3(0, value, 0),
        _ => new Double3(0, 0, value),
    };
}
