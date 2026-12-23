using System;
using System.Runtime.CompilerServices;

namespace RedStrata.Core.Mathematics;

/// <summary>Small exact integer and rounding helpers. All results are platform-independent.</summary>
public static class MathX
{
    /// <summary>Floor division for a positive divisor: -1 / 16 = -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv(int a, int b)
    {
        int q = a / b;
        return (a % b != 0 && (a ^ b) < 0) ? q - 1 : q;
    }

    /// <summary>Non-negative remainder for a positive divisor: FloorMod(-1, 16) = 15.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorMod(int a, int b)
    {
        int m = a % b;
        return m < 0 ? m + b : m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorToInt(double v) => (int)Math.Floor(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CeilToInt(double v) => (int)Math.Ceiling(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>Quintic fade curve 6t^5 - 15t^4 + 10t^3 used by gradient noise.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Log2Ceil(int v)
    {
        if (v <= 1) return 0;
        return 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(v - 1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int NextPowerOfTwo(int v) => v <= 1 ? 1 : 1 << Log2Ceil(v);

    /// <summary>Packs two ints into a long key (X high, Z low), the same layout for every platform.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Pack(int x, int z) => ((long)x << 32) | (uint)z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UnpackX(long key) => (int)(key >> 32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UnpackZ(long key) => (int)key;
}
