using System;
using System.Collections.Generic;
using System.Threading;
using RedStrata.Simulation;
using RedStrata.Testing;

namespace RedStrata.Simulation.Tests;

/// <summary>Event payload used by the visibility test.</summary>
internal struct Ping
{
    public int Value;
}

/// <summary>Intent submission, validation and event visibility tests.</summary>
public sealed class SimIntentTests
{
    private static List<Bump> RunConcurrentIntents()
    {
        using var host = SimTest.NewHost(false, 5);
        var seen = new List<Bump>();
        host.Scheduler.Add(SimTest.Sys("Collect", SimPhase.PreSim, (in TickContext ctx) =>
        {
            foreach (var b in ctx.Intents.Accepted<Bump>()) seen.Add(b);
        }));
        var threads = new Thread[4];
        for (int t = 0; t < 4; t++)
        {
            int source = t;
            threads[t] = new Thread(() =>
            {
                for (int i = 0; i < 50; i++)
                    host.Intents.Submit(new Bump(i, i % 7), 0, source);
            });
            threads[t].Start();
        }
        foreach (var th in threads) th.Join();
        host.Step();
        return seen;
    }

    [Test]
    public static void ConcurrentSubmissionDrainsDeterministically()
    {
        var first = RunConcurrentIntents();
        var second = RunConcurrentIntents();
        Assert.Equal(200, first.Count, "all 200 intents accepted");
        Assert.Equal(first.Count, second.Count, "same count on second host");
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Dx, second[i].Dx, "same order");
            Assert.Equal(first[i].Dy, second[i].Dy, "same order");
        }
    }

    [Test]
    public static void ValidationRejectionEmitsEvent()
    {
        using var host = SimTest.NewHost(false, 5);
        host.Intents.Submit(new Bump(1, -1), 0, 0);
        int rejected = -1;
        host.Scheduler.Add(SimTest.Sys("Watch", SimPhase.Gameplay, (in TickContext ctx) =>
        {
            rejected = ctx.Events.Current<IntentRejected>().Length;
        }));
        host.Step();
        Assert.Equal(1, rejected, "one rejection event in the same tick");
        Assert.Equal(0, host.Intents.Accepted<Bump>().Length, "rejected intent not accepted");
    }

    [Test]
    public static void EventsVisibleSameAndNextTickThenCleared()
    {
        using var host = SimTest.NewHost(false, 5);
        int inputCur0 = -1, inputPrev1 = -1, inputPrev2 = -1;
        int gameCur0 = -1, postCur0 = -1, postPrev0 = -1, inputCur1 = -1;
        host.Scheduler.Add(SimTest.Sys("Input", SimPhase.Input, (in TickContext ctx) =>
        {
            if (ctx.Tick == 0) inputCur0 = ctx.Events.Current<Ping>().Length;
            if (ctx.Tick == 1) { inputPrev1 = ctx.Events.Previous<Ping>().Length; inputCur1 = ctx.Events.Current<Ping>().Length; }
            if (ctx.Tick == 2) inputPrev2 = ctx.Events.Previous<Ping>().Length;
        }));
        host.Scheduler.Add(SimTest.Sys("Publisher", SimPhase.Gameplay, (in TickContext ctx) =>
        {
            if (ctx.Tick == 0) ctx.Events.Publish(new Ping { Value = 1 });
        }));
        host.Scheduler.Add(SimTest.Sys("GameReader", SimPhase.Gameplay, (in TickContext ctx) =>
        {
            if (ctx.Tick == 0) gameCur0 = ctx.Events.Current<Ping>().Length;
        }));
        host.Scheduler.Add(SimTest.Sys("Post", SimPhase.PostSim, (in TickContext ctx) =>
        {
            if (ctx.Tick == 0) { postCur0 = ctx.Events.Current<Ping>().Length; postPrev0 = ctx.Events.Previous<Ping>().Length; }
        }));
        host.RunFor(3);
        Assert.Equal(0, inputCur0, "not visible before publish");
        Assert.Equal(1, gameCur0, "visible to later Gameplay system in same tick");
        Assert.Equal(1, postCur0, "visible in PostSim of same tick");
        Assert.Equal(0, postPrev0, "not yet previous in its own tick");
        Assert.Equal(1, inputPrev1, "visible as previous next tick");
        Assert.Equal(0, inputCur1, "cleared next tick");
        Assert.Equal(0, inputPrev2, "discarded after next tick");
    }

    [Test]
    public static void AcceptedSourcesMatchAcceptedWhenSomeAreRejected()
    {
        using var host = SimTest.NewHost(false, 5);
        Assert.Equal(0, host.Intents.AcceptedSources<Bump>().Length, "nothing drained yet");

        // Dx carries the source, so the pairing can be checked; a negative Dy is rejected by the validator.
        ulong tick = host.Clock.TickNumber;
        foreach ((int source, int dy) in new[] { (2, 1), (1, 1), (2, -1), (1, -1), (1, 3), (2, 2), (-4, 1) })
        {
            host.Intents.Submit(new Bump(source, dy), tick, source);
        }

        host.Intents.Submit(new Bump(9, 1), tick + 1, 9);
        host.Step();
        Assert.SequenceEqual([-4, 1, 1, 2, 2], host.Intents.AcceptedSources<Bump>().ToArray());
        ReadOnlySpan<Bump> accepted = host.Intents.Accepted<Bump>();
        ReadOnlySpan<int> sources = host.Intents.AcceptedSources<Bump>();
        Assert.Equal(accepted.Length, sources.Length);
        for (int i = 0; i < accepted.Length; i++) Assert.Equal(accepted[i].Dx, sources[i]);

        host.Step();
        Assert.SequenceEqual([9], host.Intents.AcceptedSources<Bump>().ToArray());
        host.Step();
        Assert.Equal(0, host.Intents.AcceptedSources<Bump>().Length, "valid until the next drain");
    }

    private readonly record struct Unregistered(int Value) : IIntent;

    [Test]
    public static void AcceptedSourcesOfAnUnknownTypeAreEmpty()
    {
        using var host = SimTest.NewHost(false, 5);
        Assert.Equal(0, host.Intents.AcceptedSources<Unregistered>().Length);
    }

    [Test]
    public static void SubmitAndDrainDoNotAllocate()
    {
        using var host = SimTest.NewHost(false, 5);
        using NoGcScope scope = NoGcScope.Enter();
        long before = 0;
        int seen = 0;
        for (int i = 0; i < 1100; i++)
        {
            if (i == 100) before = GC.GetAllocatedBytesForCurrentThread();
            for (int source = 3; source > 0; source--) host.Intents.Submit(new Bump(source, 1), (ulong)i, source);
            host.Intents.Drain((ulong)i);
            seen += host.Intents.AcceptedSources<Bump>().Length;
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(3300, seen);
    }
}
