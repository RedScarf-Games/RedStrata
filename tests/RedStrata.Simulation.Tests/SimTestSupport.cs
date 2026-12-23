using System;
using RedStrata.Core.Determinism;
using RedStrata.Entities;
using RedStrata.Simulation;

namespace RedStrata.Simulation.Tests;

internal struct Acc0 { public long V; }
internal struct Acc1 { public long V; }
internal struct Acc2 { public long V; }
internal struct Acc3 { public long V; }
internal struct Acc4 { public long V; }
internal struct Acc5 { public long V; }

internal readonly record struct Bump(int Dx, int Dy) : IIntent;

/// <summary>Body of a lambda-backed test system.</summary>
internal delegate void RunBody(in TickContext ctx);

/// <summary>Test system whose behaviour is supplied by a delegate.</summary>
internal sealed class LambdaSystem : ISystem
{
    private readonly RunBody _body;

    public LambdaSystem(string name, SimPhase phase, RunBody body)
    {
        Name = name;
        Phase = phase;
        _body = body;
    }

    public string Name { get; }
    public SimPhase Phase { get; }
    public Cadence Cadence { get; set; } = Cadence.EveryTick;
    public Type[] Reads { get; set; } = Array.Empty<Type>();
    public Type[] Writes { get; set; } = Array.Empty<Type>();
    public string[] Before { get; set; } = Array.Empty<string>();
    public string[] After { get; set; } = Array.Empty<string>();
    public bool RegionScoped { get; set; }

    public void Run(in TickContext ctx) => _body(in ctx);
}

/// <summary>Shared fixtures for the simulation tests.</summary>
internal static class SimTest
{
    public static SimulationHost NewHost(bool parallel, ulong seed)
    {
        var host = new SimulationHost(new SimulationOptions(Seed: seed, Parallel: parallel, WorkerCount: 4));
        host.Intents.Register<Bump>(ValidateBump);
        return host;
    }

    public static string? ValidateBump(in Bump b) => b.Dy < 0 ? "negative dy" : null;

    public static void SeedEntities(EntityWorld w, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Entity e = w.Create();
            w.Add(e, new Acc0());
            w.Add(e, new Acc1());
            w.Add(e, new Acc2());
            w.Add(e, new Acc3());
            w.Add(e, new Acc4());
            w.Add(e, new Acc5());
        }
    }

    /// <summary>Order-sensitive checksum over every Acc component column.</summary>
    public static long Checksum(EntityWorld w)
    {
        long s = 0;
        foreach (var r in w.Query().With<Acc0>().Build().Each<Acc0>()) s = unchecked(s * 31 + r.C1.V);
        foreach (var r in w.Query().With<Acc1>().Build().Each<Acc1>()) s = unchecked(s * 31 + r.C1.V);
        foreach (var r in w.Query().With<Acc2>().Build().Each<Acc2>()) s = unchecked(s * 31 + r.C1.V);
        foreach (var r in w.Query().With<Acc3>().Build().Each<Acc3>()) s = unchecked(s * 31 + r.C1.V);
        foreach (var r in w.Query().With<Acc4>().Build().Each<Acc4>()) s = unchecked(s * 31 + r.C1.V);
        foreach (var r in w.Query().With<Acc5>().Build().Each<Acc5>()) s = unchecked(s * 31 + r.C1.V);
        return s;
    }

    public static LambdaSystem Sys(string name, SimPhase phase, RunBody body) => new(name, phase, body);

    /// <summary>Writes one accumulator column per tick, derived from tick and row index.</summary>
    public static void Mutate0(in TickContext ctx)
    {
        foreach (var r in ctx.Entities.Query().With<Acc0>().Build().Each<Acc0>())
            r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick + 1);
    }

    public static void Mutate1(in TickContext ctx)
    {
        foreach (var r in ctx.Entities.Query().With<Acc1>().Build().Each<Acc1>())
            r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick + 2);
    }

    public static void Mutate2(in TickContext ctx)
    {
        foreach (var r in ctx.Entities.Query().With<Acc2>().Build().Each<Acc2>())
            r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick + 3);
    }

    public static void Mutate3(in TickContext ctx)
    {
        foreach (var r in ctx.Entities.Query().With<Acc3>().Build().Each<Acc3>())
            r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick + 4);
    }

    public static void Mutate4(in TickContext ctx)
    {
        foreach (var r in ctx.Entities.Query().With<Acc4>().Build().Each<Acc4>())
            r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick + 5);
    }

    public static void Mutate5(in TickContext ctx)
    {
        foreach (var r in ctx.Entities.Query().With<Acc5>().Build().Each<Acc5>())
            r.C1.V = unchecked(r.C1.V * 31 + (long)ctx.Tick + 6);
    }
}
