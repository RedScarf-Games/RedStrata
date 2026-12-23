using System;
using System.Collections.Generic;
using RedStrata.Simulation;
using RedStrata.Testing;

namespace RedStrata.Simulation.Tests;

/// <summary>Scheduler ordering, validation and cadence tests.</summary>
public sealed class SimSchedulerOrderTests
{
    [Test]
    public static void BeforeAfterOrdersSystemsWithinPhase()
    {
        using var host = SimTest.NewHost(false, 1);
        var log = new List<string>();
        var a = SimTest.Sys("A", SimPhase.Gameplay, (in TickContext ctx) => log.Add("A"));
        var b = SimTest.Sys("B", SimPhase.Gameplay, (in TickContext ctx) => log.Add("B"));
        var c = SimTest.Sys("C", SimPhase.Gameplay, (in TickContext ctx) => log.Add("C"));
        b.After = new[] { "A" };
        c.After = new[] { "B" };
        // Registered out of order on purpose.
        host.Scheduler.Add(c);
        host.Scheduler.Add(a);
        host.Scheduler.Add(b);
        host.Step();
        Assert.Equal(3, log.Count, "all systems run");
        Assert.Equal("A", log[0]);
        Assert.Equal("B", log[1]);
        Assert.Equal("C", log[2]);
    }

    [Test]
    public static void BeforeDeclarationIsHonoured()
    {
        using var host = SimTest.NewHost(false, 1);
        var log = new List<string>();
        var x = SimTest.Sys("X", SimPhase.PreSim, (in TickContext ctx) => log.Add("X"));
        var y = SimTest.Sys("Y", SimPhase.PreSim, (in TickContext ctx) => log.Add("Y"));
        x.Before = new[] { "Y" };
        host.Scheduler.Add(y);
        host.Scheduler.Add(x);
        host.Step();
        Assert.Equal("X", log[0]);
        Assert.Equal("Y", log[1]);
    }

    [Test]
    public static void OrderingCycleThrows()
    {
        using var host = SimTest.NewHost(false, 1);
        var a = SimTest.Sys("CycA", SimPhase.World, (in TickContext ctx) => { });
        var b = SimTest.Sys("CycB", SimPhase.World, (in TickContext ctx) => { });
        a.After = new[] { "CycB" };
        b.After = new[] { "CycA" };
        host.Scheduler.Add(a);
        host.Scheduler.Add(b);
        Assert.Throws<InvalidOperationException>(() => host.Scheduler.Build());
    }

    [Test]
    public static void UnknownOrderingNameThrows()
    {
        using var host = SimTest.NewHost(false, 1);
        var a = SimTest.Sys("Lone", SimPhase.World, (in TickContext ctx) => { });
        a.After = new[] { "Nope" };
        host.Scheduler.Add(a);
        Assert.Throws<InvalidOperationException>(() => host.Scheduler.Build());
    }

    [Test]
    public static void CadenceRunsEveryNTicks()
    {
        using var host = SimTest.NewHost(false, 1);
        var ticks = new List<ulong>();
        var s = SimTest.Sys("Every3", SimPhase.Gameplay, (in TickContext ctx) => ticks.Add(ctx.Tick));
        s.Cadence = new Cadence(3, 0);
        host.Scheduler.Add(s);
        host.RunFor(9);
        Assert.Equal(3, ticks.Count, "runs on ticks 0, 3, 6");
        Assert.Equal(0UL, ticks[0]);
        Assert.Equal(3UL, ticks[1]);
        Assert.Equal(6UL, ticks[2]);
    }

    [Test]
    public static void CadenceOffsetStaggersRuns()
    {
        using var host = SimTest.NewHost(false, 1);
        var first = new List<ulong>();
        var second = new List<ulong>();
        var a = SimTest.Sys("Stag0", SimPhase.Gameplay, (in TickContext ctx) => first.Add(ctx.Tick));
        var b = SimTest.Sys("Stag1", SimPhase.Gameplay, (in TickContext ctx) => second.Add(ctx.Tick));
        a.Cadence = new Cadence(3, 0);
        b.Cadence = new Cadence(3, 1);
        host.Scheduler.Add(a);
        host.Scheduler.Add(b);
        host.RunFor(9);
        Assert.Equal(3, second.Count, "offset run on ticks 2, 5, 8");
        Assert.Equal(2UL, second[0]);
        Assert.Equal(5UL, second[1]);
        Assert.Equal(8UL, second[2]);
        foreach (ulong t in second)
            Assert.False(first.Contains(t), "staggered systems never share a tick");
    }
}
