using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Simulation;
using RedStrata.Testing;
using RedStrata.World.Regions;

namespace RedStrata.Simulation.Tests;

/// <summary>Determinism, allocation and frozen-entity tests.</summary>
public sealed class SimDeterminismTests
{
    /// <summary>Folds accepted <see cref="Bump"/> intents into every entity's Acc0 value.</summary>
    private static void AddIntentConsumer(SimulationHost host)
    {
        host.Scheduler.Add(SimTest.Sys("Apply", SimPhase.Gameplay, (in TickContext ctx) =>
        {
            ReadOnlySpan<Bump> bumps = ctx.Intents.Accepted<Bump>();
            if (bumps.Length == 0) return;
            foreach (var r in ctx.Entities.Query().With<Acc0>().Build().Each<Acc0>())
                foreach (var b in bumps)
                    r.C1.V = unchecked(r.C1.V * 31 + b.Dx * 1000 + b.Dy);
        }));
    }

    private static void Seeded(SimulationHost host)
    {
        SimTest.SeedEntities(host.Entities, 32);
        host.Scheduler.Add(SimTest.Sys("Hash", SimPhase.Gameplay, (in TickContext ctx) =>
        {
            foreach (var r in ctx.Entities.Query().With<Acc0>().Build().Each<Acc0>())
                r.C1.V = (long)Hash64.Mix(ctx.TickSeed, (long)r.Entity.Index);
        }));
        host.Scheduler.Add(SimTest.Sys("Mut", SimPhase.Gameplay, SimTest.Mutate1));
        AddIntentConsumer(host);
        host.Intents.Submit(new Bump(1, 2), 0, 0);
        host.Intents.Submit(new Bump(3, 4), 0, 1);
    }

    [Test]
    public static void SameSeedAndIntentsGiveSameStateAfter500Ticks()
    {
        using var a = SimTest.NewHost(false, 99);
        using var b = SimTest.NewHost(false, 99);
        Seeded(a);
        Seeded(b);
        a.RunFor(500);
        b.RunFor(500);
        Assert.Equal(a.StateHash(), b.StateHash(), "state hash matches");
    }

    [Test]
    public static void DifferentIntentsGiveDifferentStateHash()
    {
        using var a = SimTest.NewHost(false, 99);
        using var b = SimTest.NewHost(false, 99);
        // Identical entities and systems on both hosts; only the submitted intents differ.
        // No system overwrites Acc0 here, so the intent-driven writes persist into the hash.
        SetupIntentOnly(a, 2);
        SetupIntentOnly(b, 2);
        a.Intents.Submit(new Bump(1, 2), 0, 0);
        a.Intents.Submit(new Bump(3, 4), 0, 1);
        b.Intents.Submit(new Bump(1, 2), 0, 0);
        b.Intents.Submit(new Bump(5, 6), 0, 1);
        a.RunFor(50);
        b.RunFor(50);
        Assert.NotEqual(a.StateHash(), b.StateHash(), "different intents diverge the state hash");
    }

    private static void SetupIntentOnly(SimulationHost host, int unused)
    {
        SimTest.SeedEntities(host.Entities, 32);
        AddIntentConsumer(host);
    }

    [Test]
    public static void SteadyStateTickAllocatesNothing()
    {
        using var host = SimTest.NewHost(false, 3);
        SimTest.SeedEntities(host.Entities, 64);
        // Queries are built once and captured: QueryBuilder.Build allocates per call (Entities module).
        var q0 = host.Entities.Query().With<Acc0>().Build();
        var q1 = host.Entities.Query().With<Acc1>().Build();
        var q2 = host.Entities.Query().With<Acc2>().Build();
        var q3 = host.Entities.Query().With<Acc3>().Build();
        for (int i = 0; i < 8; i++)
        {
            int k = i % 4;
            RunBody body = k switch
            {
                0 => (in TickContext ctx) => { foreach (var r in q0.Each<Acc0>()) r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick); },
                1 => (in TickContext ctx) => { foreach (var r in q1.Each<Acc1>()) r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick); },
                2 => (in TickContext ctx) => { foreach (var r in q2.Each<Acc2>()) r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick); },
                _ => (in TickContext ctx) => { foreach (var r in q3.Each<Acc3>()) r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick); },
            };
            host.Scheduler.Add(SimTest.Sys("Alloc" + i, SimPhase.Gameplay, body));
        }
        host.RunFor(50);
        long before = GC.GetAllocatedBytesForCurrentThread();
        host.RunFor(100);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before, "bytes allocated over 100 warm ticks");
    }

    [Test]
    public static void FrozenMembersSkippedByDefaultQueries()
    {
        using var host = SimTest.NewHost(false, 3);
        var w = host.Entities;
        for (int i = 0; i < 10; i++)
        {
            Entity e = w.Create();
            w.Add(e, new Acc0());
            w.Add(e, new RegionMember { Pos = new RegionPos(0, 0) });
            if (i % 2 == 0) w.Add<Frozen>(e);
        }
        int live = 0;
        foreach (var r in w.Query().With<Acc0>().Build().Each<Acc0>()) live++;
        int all = 0;
        foreach (var r in w.Query().With<Acc0>().IncludeFrozen().Build().Each<Acc0>()) all++;
        Assert.Equal(5, live, "frozen entities excluded");
        Assert.Equal(10, all, "IncludeFrozen returns every entity");
    }
}
