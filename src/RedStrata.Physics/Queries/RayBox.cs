using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Queries;

/// <summary>A ray with a direction of length 1 against one box.</summary>
internal static class RayBox
{
    /// <summary>True when the ray enters the box within <paramref name="maxT"/>. A box that holds the origin is not entered.</summary>
    /// <param name="o">Origin.</param>
    /// <param name="d">Direction.</param>
    /// <param name="box">Box.</param>
    /// <param name="maxT">Longest distance.</param>
    /// <param name="t">Distance of the entry.</param>
    /// <param name="axis">Axis of the side that was entered, 0 to 2.</param>
    /// <param name="side">-1 for the low side of the axis, 1 for the high one.</param>
    public static bool Hits(Double3 o, Double3 d, in Aabb box, double maxT, out double t, out int axis, out int side) =>
        Clip(o, d, in box, out t, out double leave, out axis, out side) && leave >= 0 && t >= 0 && t <= maxT && axis >= 0;

    /// <summary>True when any part of the ray up to <paramref name="maxT"/> lies in or on the box.</summary>
    public static bool Reaches(Double3 o, Double3 d, in Aabb box, double maxT) =>
        Clip(o, d, in box, out double enter, out double leave, out _, out _) && leave >= 0 && enter <= maxT;

    private static bool Clip(Double3 o, Double3 d, in Aabb box, out double enter, out double leave, out int axis, out int side)
    {
        enter = double.NegativeInfinity;
        leave = double.PositiveInfinity;
        axis = -1;
        side = 0;
        return ClipAxis(o.X, d.X, box.Min.X, box.Max.X, 0, ref enter, ref leave, ref axis, ref side)
            && ClipAxis(o.Y, d.Y, box.Min.Y, box.Max.Y, 1, ref enter, ref leave, ref axis, ref side)
            && ClipAxis(o.Z, d.Z, box.Min.Z, box.Max.Z, 2, ref enter, ref leave, ref axis, ref side);
    }

    private static bool ClipAxis(double o, double d, double min, double max, int index, ref double enter, ref double leave, ref int axis, ref int side)
    {
        if (d == 0) return o >= min && o <= max;
        double first = (min - o) / d;
        double second = (max - o) / d;
        int sign = -1;
        if (first > second)
        {
            (first, second) = (second, first);
            sign = 1;
        }

        if (first > enter)
        {
            enter = first;
            axis = index;
            side = sign;
        }

        if (second < leave) leave = second;
        return enter <= leave;
    }
}
