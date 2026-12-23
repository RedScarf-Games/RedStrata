using System;
using System.Diagnostics;
using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests;

/// <summary>Query filters, change versions, frozen/disabled exclusion and iteration APIs.</summary>
public static class QueryTests
{
    [Test]
    public static void WithWithoutFilters()
    {
        var w = new EntityWorld();
        Entity a = w.Create(); w.Add(a, new Pos(1, 0));
        Entity b = w.Create(); w.Add(b, new Pos(2, 0)); w.Add<Tag>(b);
        Entity c = w.Create(); w.Add<Tag>(c);
        Assert.Equal(2, w.Query().With<Pos>().Build().Count());
        Assert.Equal(1, w.Query().With<Pos>().Without<Tag>().Build().Count());
        Assert.Equal(2, w.Query().With<Tag>().Build().Count());
        Assert.Equal(1, w.Query().With<Tag>().Without<Pos>().Build().Count());
    }

    [Test]
    public static void QueryRefreshesOnNewArchetype()
    {
        var w = new EntityWorld();
        QueryView q = w.Query().With<Pos>().Build();
        Assert.Equal(0, q.Count());
        Entity e = w.Create();
        w.Add(e, new Pos(0, 0));
        Assert.Equal(1, q.Count());
        w.Add(e, new Vel(1, 1));
        Assert.Equal(1, q.Count());
        w.Remove<Pos>(e);
        Assert.Equal(0, q.Count());
    }

    [Test]
    public static void ChunkSpansExposeData()
    {
        var w = new EntityWorld();
        for (int i = 0; i < 10; i++)
        {
            Entity e = w.Create();
            w.Add(e, new Mark { Value = i });
        }
        int sum = 0;
        int n = 0;
        foreach (ChunkView v in w.Query().With<Mark>().Build().Chunks())
        {
            ReadOnlySpan<Mark> marks = v.Read<Mark>();
            Assert.Equal(v.Count, v.Entities.Length);
            for (int i = 0; i < marks.Length; i++) { sum += marks[i].Value; n++; }
        }
        Assert.Equal(10, n);
        Assert.Equal(45, sum);
    }

    [Test]
    public static void EachWritesAndReadsRows()
    {
        var w = new EntityWorld();
        for (int i = 0; i < 5; i++)
        {
            Entity e = w.Create();
            w.Add(e, new Pos(i, 0));
            w.Add(e, new Vel(1, 2));
        }
        foreach (var row in w.Query().With<Pos>().With<Vel>().Build().Each<Pos, Vel>())
        {
            row.C1.X += row.C2.X;
            row.C1.Y += row.C2.Y;
        }
        double sum = 0;
        foreach (var row in w.Query().With<Pos>().Build().Each<Pos>()) sum += row.C1.X;
        Assert.Near(15.0, sum, 1e-9);
    }

    [Test]
    public static void EachThreeComponents()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Pos(0, 0));
        w.Add(e, new Vel(3, 4));
        w.Add(e, new Mark { Value = 1 });
        int seen = 0;
        foreach (var row in w.Query().With<Pos>().With<Vel>().With<Mark>().Build().Each<Pos, Vel, Mark>())
        {
            Assert.True(row.Entity == e);
            row.C3.Value += 10;
            seen++;
        }
        Assert.Equal(1, seen);
        Assert.Equal(11, w.Get<Mark>(e).Value);
    }

    [Test]
    public static void WriteBumpsChangeVersion()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Mark { Value = 0 });
        long mark = w.AdvanceVersion();
        Assert.Equal(0, w.Query().With<Mark>().ChangedSince(mark).Build().Count());
        w.AdvanceVersion();
        foreach (var row in w.Query().With<Mark>().Build().Each<Mark>()) row.C1.Value = 1;
        Assert.Equal(1, w.Query().With<Mark>().ChangedSince(mark).Build().Count());
        Assert.Equal(0, w.Query().With<Mark>().ChangedSince(w.Version).Build().Count());
    }

    [Test]
    public static void FrozenAndDisabledExcludedByDefault()
    {
        var w = new EntityWorld();
        Entity a = w.Create(); w.Add(a, new Mark());
        Entity f = w.Create(); w.Add(f, new Mark()); w.Add<Frozen>(f);
        Entity d = w.Create(); w.Add(d, new Mark()); w.Add<Disabled>(d);
        Assert.Equal(1, w.Query().With<Mark>().Build().Count());
        Assert.Equal(2, w.Query().With<Mark>().IncludeFrozen().Build().Count());
        Assert.Equal(2, w.Query().With<Mark>().IncludeDisabled().Build().Count());
        Assert.Equal(3, w.Query().With<Mark>().IncludeFrozen().IncludeDisabled().Build().Count());
    }

    [Test]
    public static void IterationOrderFollowsCreation()
    {
        var w = new EntityWorld();
        for (int i = 0; i < 3000; i++)
        {
            Entity e = w.Create();
            w.Add(e, new Mark { Value = i });
        }
        int expect = 0;
        foreach (var row in w.Query().With<Mark>().Build().Each<Mark>())
        {
            Assert.Equal(expect, row.C1.Value);
            expect++;
        }
        Assert.Equal(3000, expect);
    }

    [Test(Category = "slow")]
    public static void BenchmarkChunkSpans1MEntities()
    {
        const int N = 1_000_000;
        var w = new EntityWorld();
        for (int i = 0; i < N; i++)
        {
            Entity e = w.Create();
            w.Add(e, new Pos(i, 0));
            w.Add(e, new Vel(1, 0.5));
        }
        QueryView q = w.Query().With<Pos>().With<Vel>().Write<Pos>().Read<Vel>().Build();
        using NoGcScope noGc = NoGcScope.Enter();
        // Warm-up pass.
        Step(q);

        var sw = Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        const int Passes = 5;
        for (int p = 0; p < Passes; p++) Step(q);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        sw.Stop();

        double nsPerEntity = sw.Elapsed.TotalMilliseconds * 1e6 / ((double)N * Passes);
        Console.WriteLine($"  benchmark: {nsPerEntity:F2} ns/entity over {N} entities x {Passes} passes");
        Assert.Equal(0L, allocated);
        Assert.Equal(N, w.Query().With<Pos>().Build().Count());
    }

    private static void Step(QueryView q)
    {
        foreach (ChunkView v in q.Chunks())
        {
            Span<Pos> pos = v.Write<Pos>();
            ReadOnlySpan<Vel> vel = v.Read<Vel>();
            for (int i = 0; i < pos.Length; i++)
            {
                pos[i].X += vel[i].X;
                pos[i].Y += vel[i].Y;
            }
        }
    }
}
