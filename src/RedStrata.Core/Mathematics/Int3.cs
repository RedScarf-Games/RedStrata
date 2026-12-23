using System;
using System.Runtime.CompilerServices;

namespace RedStrata.Core.Mathematics;

/// <summary>Integer 3D vector, used for cell coordinates (1 unit = 1 m cell).</summary>
public readonly struct Int3 : IEquatable<Int3>
{
    public readonly int X;
    public readonly int Y;
    public readonly int Z;

    public Int3(int x, int y, int z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public static Int3 Zero => default;
    public static Int3 UnitX => new(1, 0, 0);
    public static Int3 UnitY => new(0, 1, 0);
    public static Int3 UnitZ => new(0, 0, 1);

    public static Int3 operator +(Int3 a, Int3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Int3 operator -(Int3 a, Int3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Int3 operator -(Int3 a) => new(-a.X, -a.Y, -a.Z);
    public static Int3 operator *(Int3 a, int s) => new(a.X * s, a.Y * s, a.Z * s);
    public static bool operator ==(Int3 a, Int3 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    public static bool operator !=(Int3 a, Int3 b) => !(a == b);

    /// <summary>Lower corner of the cell as a double-precision point.</summary>
    public Double3 ToDouble3() => new(X, Y, Z);

    /// <summary>Centre of the cell.</summary>
    public Double3 Center => new(X + 0.5, Y + 0.5, Z + 0.5);

    public int ManhattanLength => Math.Abs(X) + Math.Abs(Y) + Math.Abs(Z);

    public bool Equals(Int3 other) => this == other;
    public override bool Equals(object? obj) => obj is Int3 o && this == o;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int GetHashCode() => (int)Determinism.Hash64.Mix3(0x9E37_79B9UL, X, Y, Z);

    public override string ToString() => $"({X}, {Y}, {Z})";
}
