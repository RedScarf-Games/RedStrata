using System;
using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests;

/// <summary>Query cache: repeated builds allocate nothing, signatures stay distinct, cached queries see new archetypes.</summary>
public static class QueryAllocTests
{
    [Test]
    public static void RepeatedBuildAllocatesNothing()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Pos(1, 2));
        QueryBuilder b = w.Query().With<Pos>().Without<Vel>().Write<Mark>();
        using NoGcScope noGc = NoGcScope.Enter();
        b.Build();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            b.Build();
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }

    [Test]
    public static void SameSignatureViewsFilterIndependently()
    {
        var w = new EntityWorld();
        Entity a = w.Create();
        w.Add(a, new Pos(1, 2));
        long since = w.Version;
        w.AdvanceVersion();
        Entity b = w.Create();
        w.Add(b, new Pos(3, 4));
        w.Set(a, new Pos(5, 6));

        QueryView all = w.Query().With<Pos>().Build();
        QueryView changed = w.Query().With<Pos>().ChangedSince(since).Build();
        QueryView allAgain = w.Query().With<Pos>().Build();

        Assert.Equal(2, all.Count());
        Assert.Equal(2, allAgain.Count());
        Assert.Equal(2, changed.Count());

        QueryView none = w.Query().With<Pos>().ChangedSince(w.Version).Build();
        Assert.Equal(0, none.Count());
        Assert.Equal(2, all.Count());
    }

    [Test]
    public static void DifferentSignaturesGiveDistinctCounts()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Pos(1, 2));
        Assert.Equal(1, w.Query().With<Pos>().Build().Count());
        Assert.Equal(0, w.Query().With<Vel>().Build().Count());
        Assert.Equal(1, w.Query().With<Pos>().Without<Vel>().Build().Count());
    }

    [Test]
    public static void CachedQuerySeesLaterArchetypes()
    {
        var w = new EntityWorld();
        QueryView q = w.Query().With<Pos>().Build();
        Assert.Equal(0, q.Count());

        Entity e = w.Create();
        w.Add(e, new Pos(1, 2));
        QueryView again = w.Query().With<Pos>().Build();
        Assert.Equal(1, again.Count());

        Entity f = w.Create();
        w.Add(f, new Pos(3, 4));
        w.Add(f, new Vel(5, 6));
        Assert.Equal(2, q.Count());
    }

    /// <summary>One entity that comes and goes, alone in its archetype and at the border of a full chunk.</summary>
    [Test]
    public static void ACountThatMovesAroundAChunkBorderAllocatesNothing()
    {
        var w = new EntityWorld();
        QueryView q = w.Query().With<Pos>().Build();
        for (int round = 0; round < 2; round++)
        {
            int count = q.Count();
            Cycle(w);
            using (NoGcScope.Enter())
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++) Cycle(w);
                Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            Assert.Equal(count, q.Count());
            Entity last = default;
            while (round == 0 && ChunksOf(q) < 2) w.Add(last = w.Create(), new Pos(1, 2));
            w.Destroy(last);
        }

        Assert.Equal(1, ChunksOf(q));
    }

    /// <summary>A reused chunk looks like a new one: nothing of its earlier rows and versions shows.</summary>
    [Test]
    public static void AReusedChunkShowsNothingOfItsPast()
    {
        var w = new EntityWorld();
        Entity old = w.Create();
        w.Add(old, new Pos(1, 2));
        w.Add(old, new Vel(3, 4));
        w.AdvanceVersion();
        w.Set(old, new Vel(5, 6));
        w.Destroy(old);
        Assert.Equal(0, w.Query().With<Vel>().Build().Count());

        long since = w.Version;
        w.AdvanceVersion();
        Entity e = w.Create();
        w.Add(e, new Pos(7, 8));
        w.Add(e, new Vel(9, 10));
        Assert.Equal(new Vel(9, 10), w.Get<Vel>(e));
        Assert.Equal(new Pos(7, 8), w.Get<Pos>(e));
        Assert.Equal(1, w.Query().With<Vel>().ChangedSince(since).Build().Count());

        var fresh = new EntityWorld();
        fresh.Destroy(fresh.Create());
        Entity same = fresh.Create();
        fresh.Add(same, new Pos(7, 8));
        fresh.Add(same, new Vel(9, 10));
        Assert.Equal(e, same);
        Assert.Equal(fresh.ComputeStateHash(), w.ComputeStateHash());
    }

    /// <summary>Several chunks that empty one after the other, then fill again: rows, indices and handles stay right.</summary>
    [Test]
    public static void ChunksEmptyAndFillAgain()
    {
        var w = new EntityWorld();
        QueryView q = w.Query().With<Pos>().Build();
        var alive = new System.Collections.Generic.List<Entity>();
        for (int round = 0; round < 3; round++)
        {
            while (ChunksOf(q) < 4)
            {
                Entity e = w.Create();
                w.Add(e, new Pos(e.Index, round));
                alive.Add(e);
            }

            int right = 0;
            foreach (ChunkView chunk in q.Chunks())
                foreach (Entity e in chunk.Entities) right += w.Get<Pos>(e).X == e.Index ? 1 : 0;
            Assert.Equal(alive.Count, right);
            foreach (Entity e in alive) Assert.Equal((double)e.Index, w.Get<Pos>(e).X);
            Assert.Equal(alive.Count, q.Count());
            int keep = round == 1 ? 0 : 3;
            while (alive.Count > keep)
            {
                int at = alive.Count * 7 / 11;
                Assert.True(w.Destroy(alive[at]));
                alive.RemoveAt(at);
            }
        }
    }

    private static void Cycle(EntityWorld w)
    {
        Entity e = w.Create();
        w.Add(e, new Pos(1, 2));
        w.Destroy(e);
    }

    private static int ChunksOf(QueryView q)
    {
        int n = 0;
        foreach (ChunkView _ in q.Chunks()) n++;
        return n;
    }
}
