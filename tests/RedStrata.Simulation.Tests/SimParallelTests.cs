using System;
using RedStrata.Simulation;
using RedStrata.Testing;

namespace RedStrata.Simulation.Tests;

/// <summary>Parallel batch execution must match serial execution exactly.</summary>
public sealed class SimParallelTests
{
    private static void AddSix(SimulationHost host)
    {
        RunBody[] bodies =
        {
            SimTest.Mutate0, SimTest.Mutate1, SimTest.Mutate2,
            SimTest.Mutate3, SimTest.Mutate4, SimTest.Mutate5,
        };
        Type[] acc =
        {
            typeof(Acc0), typeof(Acc1), typeof(Acc2),
            typeof(Acc3), typeof(Acc4), typeof(Acc5),
        };
        for (int i = 0; i < 6; i++)
        {
            var s = SimTest.Sys("Par" + i, SimPhase.Gameplay, bodies[i]);
            s.Writes = new[] { acc[i] };
            host.Scheduler.Add(s);
        }
    }

    [Test]
    public static void ParallelMatchesSerialOverTicks()
    {
        using var serial = SimTest.NewHost(false, 42);
        using var parallel = SimTest.NewHost(true, 42);
        SimTest.SeedEntities(serial.Entities, 32);
        SimTest.SeedEntities(parallel.Entities, 32);
        AddSix(serial);
        AddSix(parallel);
        serial.RunFor(200);
        parallel.RunFor(200);
        Assert.Equal(serial.StateHash(), parallel.StateHash(), "state hash matches");
    }
}
