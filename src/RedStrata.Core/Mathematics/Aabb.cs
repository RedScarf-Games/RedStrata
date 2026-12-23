using System;

namespace RedStrata.Core.Mathematics;

/// <summary>Axis-aligned box in world space. <see cref="Min"/> is inclusive, <see cref="Max"/> exclusive for cell tests.</summary>
public readonly struct Aabb : IEquatable<Aabb>
{
    public readonly Double3 Min;
    public readonly Double3 Max;

    public Aabb(Double3 min, Double3 max)
    {
        Min = min;
        Max = max;
    }

    /// <summary>Box with its bottom centre at <paramref name="feet"/>, the usual shape of a character body.</summary>
    public static Aabb FromFeet(Double3 feet, double width, double height)
    {
        double h = width * 0.5;
        return new Aabb(new Double3(feet.X - h, feet.Y, feet.Z - h), new Double3(feet.X + h, feet.Y + height, feet.Z + h));
    }

    public static Aabb FromCenter(Double3 center, Double3 halfExtents) => new(center - halfExtents, center + halfExtents);

    public static Aabb Cell(Int3 c) => new(c.ToDouble3(), new Double3(c.X + 1, c.Y + 1, c.Z + 1));

    public Double3 Size => Max - Min;
    public Double3 Center => (Min + Max) * 0.5;

    public Aabb Offset(Double3 d) => new(Min + d, Max + d);
    public Aabb Expand(double e) => new(Min - new Double3(e, e, e), Max + new Double3(e, e, e));

    /// <summary>Box swept along <paramref name="d"/>: the union of start and end boxes.</summary>
    public Aabb Sweep(Double3 d) => new(Double3.Min(Min, Min + d), Double3.Max(Max, Max + d));

    public bool Intersects(in Aabb o) =>
        Min.X < o.Max.X && Max.X > o.Min.X &&
        Min.Y < o.Max.Y && Max.Y > o.Min.Y &&
        Min.Z < o.Max.Z && Max.Z > o.Min.Z;

    public bool Contains(Double3 p) =>
        p.X >= Min.X && p.X < Max.X && p.Y >= Min.Y && p.Y < Max.Y && p.Z >= Min.Z && p.Z < Max.Z;

    /// <summary>First and last cells overlapped by the box (inclusive), treating faces exactly on a cell border as not overlapping.</summary>
    public void CellRange(out Int3 first, out Int3 last)
    {
        first = Min.FloorToCell();
        last = new Int3(MathX.CeilToInt(Max.X) - 1, MathX.CeilToInt(Max.Y) - 1, MathX.CeilToInt(Max.Z) - 1);
    }

    public bool Equals(Aabb other) => Min == other.Min && Max == other.Max;
    public override bool Equals(object? obj) => obj is Aabb o && Equals(o);
    public override int GetHashCode() => HashCode.Combine(Min, Max);
    public override string ToString() => $"[{Min} .. {Max}]";
}
