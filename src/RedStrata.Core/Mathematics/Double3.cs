using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace RedStrata.Core.Mathematics;

/// <summary>Double-precision 3D vector for world positions (precise at ±10 000 km).</summary>
public readonly struct Double3 : IEquatable<Double3>
{
    public readonly double X;
    public readonly double Y;
    public readonly double Z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Double3(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static Double3 Zero => default;
    public static Double3 One => new(1, 1, 1);
    public static Double3 UnitX => new(1, 0, 0);
    public static Double3 UnitY => new(0, 1, 0);
    public static Double3 UnitZ => new(0, 0, 1);

    public static Double3 operator +(Double3 a, Double3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Double3 operator -(Double3 a, Double3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Double3 operator -(Double3 a) => new(-a.X, -a.Y, -a.Z);
    public static Double3 operator *(Double3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static Double3 operator *(double s, Double3 a) => new(a.X * s, a.Y * s, a.Z * s);
    public static Double3 operator /(Double3 a, double s) => new(a.X / s, a.Y / s, a.Z / s);
    public static bool operator ==(Double3 a, Double3 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    public static bool operator !=(Double3 a, Double3 b) => !(a == b);

    public double LengthSquared => X * X + Y * Y + Z * Z;
    public double Length => Math.Sqrt(LengthSquared);

    public static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Double3 Cross(Double3 a, Double3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public Double3 Normalized()
    {
        double len = Length;
        return len > 0 ? this / len : Zero;
    }

    public static Double3 Min(Double3 a, Double3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static Double3 Max(Double3 a, Double3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    public static Double3 Lerp(Double3 a, Double3 b, double t) => a + (b - a) * t;

    /// <summary>The cell containing this point.</summary>
    public Int3 FloorToCell() => new(MathX.FloorToInt(X), MathX.FloorToInt(Y), MathX.FloorToInt(Z));

    /// <summary>Camera-relative single-precision vector for rendering.</summary>
    public Vector3 RelativeTo(Double3 origin) => new((float)(X - origin.X), (float)(Y - origin.Y), (float)(Z - origin.Z));

    public Double3 WithX(double x) => new(x, Y, Z);
    public Double3 WithY(double y) => new(X, y, Z);
    public Double3 WithZ(double z) => new(X, Y, z);

    public double this[int axis] => axis switch
    {
        0 => X,
        1 => Y,
        2 => Z,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public Double3 With(int axis, double value) => axis switch
    {
        0 => new(value, Y, Z),
        1 => new(X, value, Z),
        2 => new(X, Y, value),
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public bool Equals(Double3 other) => this == other;
    public override bool Equals(object? obj) => obj is Double3 o && this == o;
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
}
