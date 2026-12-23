using RedStrata.Core.Determinism;

namespace Delve.Game;

/// <summary>Small deterministic random generator built on <see cref="Hash64"/> (splitmix64 style).</summary>
public struct DelveRng
{
    private ulong _state;

    /// <summary>Creates a generator from a seed.</summary>
    public DelveRng(ulong seed)
    {
        _state = seed;
    }

    /// <summary>Creates a generator for one (seed, tick, id) triple.</summary>
    public static DelveRng For(ulong seed, long tick, int id)
    {
        return new DelveRng(Hash64.Mix(Hash64.Mix(seed, tick), id));
    }

    /// <summary>Next 64 random bits.</summary>
    public ulong Next()
    {
        return Hash64.Next(ref _state);
    }

    /// <summary>Uniform integer in [0, n). n must be at least 1.</summary>
    public int Below(int n)
    {
        if (n <= 1)
        {
            return 0;
        }
        return Hash64.Below(Next(), n);
    }

    /// <summary>Uniform double in [0, 1).</summary>
    public double Unit()
    {
        return Hash64.ToUnit(Next());
    }
}
