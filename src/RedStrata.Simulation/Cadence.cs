using System;

namespace RedStrata.Simulation;

/// <summary>
/// How often a system runs: every <see cref="Every"/> ticks, starting at tick <see cref="Offset"/>
/// (used to stagger systems that share a period).
/// </summary>
public readonly struct Cadence : IEquatable<Cadence>
{
    /// <summary>Runs on every tick.</summary>
    public static readonly Cadence EveryTick = new(1, 0);

    /// <summary>Creates a cadence. <paramref name="every"/> must be at least 1 and <paramref name="offset"/> in [0, every).</summary>
    public Cadence(int every, int offset = 0)
    {
        if (every < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(every), "Cadence period must be at least 1.");
        }
        if (offset < 0 || offset >= every)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "Cadence offset must be in [0, every).");
        }
        Every = every;
        Offset = offset;
    }

    /// <summary>Tick period.</summary>
    public int Every { get; }

    /// <summary>Stagger offset in ticks.</summary>
    public int Offset { get; }

    /// <summary>True when the system should run on <paramref name="tick"/>.</summary>
    public bool Due(ulong tick) => (tick + (ulong)Offset) % (ulong)Every == 0;

    /// <inheritdoc />
    public bool Equals(Cadence other) => Every == other.Every && Offset == other.Offset;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Cadence c && Equals(c);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Every, Offset);
}
