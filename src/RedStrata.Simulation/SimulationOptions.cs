using System;

namespace RedStrata.Simulation;

/// <summary>Configuration for a <see cref="SimulationHost"/>.</summary>
/// <param name="TickRate">Simulation ticks per second (at least 1).</param>
/// <param name="MaxCatchUp">Maximum ticks a single <c>Advance</c> call may run.</param>
/// <param name="Seed">World seed exposed to systems through <see cref="TickContext.TickSeed"/>.</param>
/// <param name="Parallel">Whether independent system batches run on the job scheduler.</param>
/// <param name="WorkerCount">Worker threads used when <paramref name="Parallel"/> is enabled.</param>
public sealed record SimulationOptions(
    int TickRate = 20,
    int MaxCatchUp = 8,
    ulong Seed = 0,
    bool Parallel = false,
    int WorkerCount = 4)
{
    /// <summary>Validates the option values, throwing <see cref="ArgumentOutOfRangeException"/> when invalid.</summary>
    public void Validate()
    {
        if (TickRate < 1 || TickRate > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(TickRate), "Tick rate must be in 1..1000.");
        }
        if (MaxCatchUp < 1 || MaxCatchUp > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCatchUp), "Max catch-up must be in 1..1000.");
        }
        if (WorkerCount < 1 || WorkerCount > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(WorkerCount), "Worker count must be in 1..64.");
        }
    }
}
