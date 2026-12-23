using System.Runtime.CompilerServices;

namespace RedStrata.Core.Determinism;

/// <summary>
/// Integer hashing for deterministic randomness (SplitMix64 finalizer). Identical on every platform and runtime;
/// never use <see cref="System.Random"/> or <c>GetHashCode</c> of strings for world data.
/// </summary>
public static class Hash64
{
    public const ulong Golden = 0x9E37_79B9_7F4A_7C15UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Finalize(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>One SplitMix64 step: advances <paramref name="state"/> and returns the next value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Next(ref ulong state)
    {
        state += Golden;
        return Finalize(state);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix(ulong seed, long a) => Finalize(seed + Golden * (ulong)a + 0x632B_E59B_D9B4_E019UL);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix2(ulong seed, int x, int z) =>
        Finalize(Finalize(seed ^ ((ulong)(uint)x * 0xD6E8_FEB8_6659_FD93UL)) ^ ((ulong)(uint)z * 0xA076_1D64_78BD_642FUL));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Mix3(ulong seed, int x, int y, int z) =>
        Finalize(Mix2(seed, x, z) ^ ((ulong)(uint)y * 0xE703_7ED1_A0B4_28DBUL));

    /// <summary>Uniform double in [0, 1) from the top 53 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToUnit(ulong h) => (h >> 11) * (1.0 / (1UL << 53));

    /// <summary>Uniform double in [-1, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToSigned(ulong h) => ToUnit(h) * 2.0 - 1.0;

    /// <summary>Uniform integer in [0, bound) without modulo bias for small bounds (Lemire's method).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Below(ulong h, int bound) => (int)(((h >> 32) * (ulong)(uint)bound) >> 32);

    /// <summary>Stable 64-bit hash of a string key (FNV-1a over UTF-16 code units). Use for ids, never for security.</summary>
    public static ulong Of(string s)
    {
        ulong h = 0xCBF2_9CE4_8422_2325UL;
        foreach (char c in s)
        {
            h ^= c;
            h *= 0x0000_0100_0000_01B3UL;
        }
        return Finalize(h);
    }
}

/// <summary>Deterministic pseudo-random stream (SplitMix64). A value type: copy it to fork a stream.</summary>
public struct DetRandom
{
    private ulong _state;

    public DetRandom(ulong seed) => _state = seed;

    public ulong NextU64() => Hash64.Next(ref _state);
    public double NextDouble() => Hash64.ToUnit(NextU64());
    public int Next(int bound) => Hash64.Below(NextU64(), bound);
    public int Next(int min, int maxExclusive) => min + Next(maxExclusive - min);
    public bool Chance(double p) => NextDouble() < p;
}
