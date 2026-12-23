using System;

namespace RedStrata.Simulation;

/// <summary>
/// Fixed-rate tick clock. Converts wall-clock deltas into whole ticks through an accumulator,
/// capped at <see cref="MaxCatchUp"/> ticks per update. Simulated time only advances by ticks.
/// </summary>
public sealed class SimClock
{
    private double _accumulator;

    /// <summary>Creates a clock.</summary>
    /// <param name="tickRate">Ticks per second, at least 1.</param>
    /// <param name="maxCatchUp">Maximum ticks produced by one update.</param>
    public SimClock(int tickRate, int maxCatchUp)
    {
        if (tickRate < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(tickRate));
        }
        if (maxCatchUp < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCatchUp));
        }
        TickRate = tickRate;
        MaxCatchUp = maxCatchUp;
    }

    /// <summary>Ticks per second.</summary>
    public int TickRate { get; }

    /// <summary>Maximum ticks per update.</summary>
    public int MaxCatchUp { get; }

    /// <summary>Length of one tick in seconds.</summary>
    public double TickSeconds => 1.0 / TickRate;

    /// <summary>Number of completed ticks. Also the index of the next tick to run.</summary>
    public ulong TickNumber { get; private set; }

    /// <summary>Total wall-clock seconds passed to <see cref="Accumulate"/>.</summary>
    public double WallSeconds { get; private set; }

    /// <summary>Simulated seconds, <c>TickNumber / TickRate</c>.</summary>
    public double SimulatedSeconds => TickNumber * TickSeconds;

    /// <summary>When true, <see cref="Accumulate"/> produces no ticks.</summary>
    public bool Paused { get; set; }

    /// <summary>
    /// Adds wall-clock time and returns how many ticks to run now. Backlog beyond
    /// <see cref="MaxCatchUp"/> is dropped so the simulation never spirals.
    /// </summary>
    public int Accumulate(double wallSeconds)
    {
        if (!(wallSeconds > 0))
        {
            return 0;
        }
        WallSeconds += wallSeconds;
        if (Paused)
        {
            return 0;
        }
        _accumulator += wallSeconds;
        int ticks = (int)Math.Floor(_accumulator / TickSeconds);
        if (ticks > MaxCatchUp)
        {
            ticks = MaxCatchUp;
            _accumulator = 0;
        }
        else
        {
            _accumulator -= ticks * TickSeconds;
        }
        return ticks;
    }

    /// <summary>Marks one tick complete.</summary>
    internal void CompleteTick() => TickNumber++;
}
