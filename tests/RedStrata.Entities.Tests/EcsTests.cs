using System;
using System.Collections.Generic;
using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests;

internal struct Pos { public double X; public double Y; public Pos(double x, double y) { X = x; Y = y; } }
internal struct Vel { public double X; public double Y; public Vel(double x, double y) { X = x; Y = y; } }
internal struct Mark { public int Value; }
internal struct Tag { }

/// <summary>Entity lifecycle, component storage, ids, prototypes, resources and command buffers.</summary>
public static class EcsTests
{
    [Test]
    public static void CreateAndDestroyReusesSlotWithNewGeneration()
    {
        var w = new EntityWorld();
        Entity a = w.Create();
        Assert.True(w.IsAlive(a));
        Assert.True(w.Destroy(a));
        Assert.False(w.IsAlive(a));
        Assert.False(w.Destroy(a));
        Entity b = w.Create();
        Assert.Equal(a.Index, b.Index);
        Assert.NotEqual(a.Generation, b.Generation);
        Assert.False(w.IsAlive(a));
        Assert.True(w.IsAlive(b));
        Assert.False(w.IsAlive(Entity.Null));
        Assert.Equal(1, w.EntityCount);
    }

    [Test]
    public static void CreateWithInitialComponents()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Pos(1, 2));
        w.Add<Tag>(e);
        Assert.True(w.Has<Pos>(e));
        Assert.True(w.Has<Tag>(e));
        Assert.False(w.Has<Vel>(e));
        Assert.Equal(1.0, w.Get<Pos>(e).X);
        Assert.True(w.TryGet(e, out Pos p) && p.Y == 2.0);
        Assert.False(w.TryGet(e, out Vel _));
    }

    [Test]
    public static void AddRemovePreservesData()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Pos(3, 4));
        w.Add(e, new Mark { Value = 7 });
        Assert.Equal(3.0, w.Get<Pos>(e).X);
        Assert.Equal(7, w.Get<Mark>(e).Value);
        w.Remove<Mark>(e);
        Assert.False(w.Has<Mark>(e));
        Assert.Equal(4.0, w.Get<Pos>(e).Y);
        w.Set(e, new Pos(9, 9));
        Assert.Equal(9.0, w.Get<Pos>(e).X);
        w.Set(e, new Mark { Value = 2 });
        Assert.Equal(2, w.Get<Mark>(e).Value);
    }

    [Test]
    public static void GetThroughRefWritesInPlace()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new Mark { Value = 1 });
        w.Get<Mark>(e).Value = 42;
        Assert.Equal(42, w.Get<Mark>(e).Value);
    }

    [Test]
    public static void DestroyedEntityComponentsAreGone()
    {
        var w = new EntityWorld();
        Entity a = w.Create();
        Entity b = w.Create();
        w.Add(a, new Mark { Value = 1 });
        w.Add(b, new Mark { Value = 2 });
        w.Destroy(a);
        Assert.Equal(2, w.Get<Mark>(b).Value);
        Assert.Throws<Exception>(() => w.Add(a, new Mark()));
    }

    [Test]
    public static void PersistentAndNetIdMaps()
    {
        var w = new EntityWorld();
        Entity e = w.Create();
        w.Add(e, new PersistentId(555));
        w.Add(e, new NetId(7));
        Assert.True(w.TryGetByPersistentId(555, out Entity p) && p == e);
        Assert.True(w.TryGetByNetId(7, out Entity n) && n == e);
        w.Remove<PersistentId>(e);
        Assert.False(w.TryGetByPersistentId(555, out _));
        Assert.True(w.TryGetByNetId(7, out _));
        w.Destroy(e);
        Assert.False(w.TryGetByNetId(7, out _));
    }

    [Test]
    public static void PrototypeSpawn()
    {
        var proto = new EntityPrototype().With(new Pos(5, 6)).With(new Mark { Value = 3 });
        Assert.Equal(2, proto.Count);
        var w = new EntityWorld();
        Entity e = w.Spawn(proto);
        Assert.True(w.IsAlive(e));
        Assert.Equal(6.0, w.Get<Pos>(e).Y);
        Assert.Equal(3, w.Get<Mark>(e).Value);
        Assert.Throws<ArgumentException>(() => proto.With(new Pos(0, 0)));
    }

    [Test]
    public static void ResourcesRoundTrip()
    {
        var w = new EntityWorld();
        Assert.False(w.TryGet(out Mark _));
        w.Set(new Mark { Value = 11 });
        Assert.Equal(11, w.Get<Mark>().Value);
        w.Get<Mark>().Value = 12;
        Assert.True(w.TryGet(out Mark m) && m.Value == 12);
    }

    [Test]
    public static void CreatingAndDestroyingDoesNotGrowMemory()
    {
        var w = new EntityWorld();
        ulong id = 0;
        void Churn(int pairs)
        {
            for (int i = 0; i < pairs; i++)
            {
                Entity e = w.Create();
                w.Add(e, new PersistentId(++id));
                w.Add(e, new NetId((uint)id));
                w.Destroy(e);
            }
        }

        Churn(10_000);
        long before = GC.GetTotalMemory(forceFullCollection: true);
        Churn(200_000);
        long grown = GC.GetTotalMemory(forceFullCollection: true) - before;
        GC.KeepAlive(w);

        // 200,000 pairs of 16-byte records would be more than 6 MB.
        Assert.True(grown < 256 * 1024, $"{grown} bytes more after 200,000 pairs");
        Assert.Equal(0, w.EntityCount);
    }

    [Test]
    public static void CommandBufferPlaybackInOrder()
    {
        var w = new EntityWorld();
        Entity old = w.Create();
        w.Add(old, new Mark { Value = 1 });
        var cb = new CommandBuffer();
        PendingEntity p = cb.Create();
        cb.Add(p, new Mark { Value = 5 });
        cb.Set(old, new Mark { Value = 2 });
        cb.Add(old, new Pos(1, 1));
        cb.Remove<Mark>(old);
        cb.Set(old, new Mark { Value = 9 });
        cb.Destroy(old);
        cb.Playback(w);
        Assert.Equal(0, cb.Count);
        Assert.False(w.IsAlive(old));
        Entity made = cb.Resolve(p);
        Assert.True(w.IsAlive(made));
        Assert.Equal(5, w.Get<Mark>(made).Value);
    }

    [Test]
    public static void CommandBufferRemoveOnPendingAndDestroy()
    {
        var w = new EntityWorld();
        var cb = new CommandBuffer();
        PendingEntity p = cb.Create();
        cb.Add(p, new Tag());
        cb.Remove<Tag>(p);
        cb.Destroy(p);
        cb.Playback(w);
        Assert.Equal(0, w.EntityCount);
    }

    [Test]
    public static void IterationOrderIsDeterministic()
    {
        var a = new EntityWorld();
        var b = new EntityWorld();
        for (int i = 0; i < 50; i++)
        {
            Entity ea = a.Create();
            Entity eb = b.Create();
            a.Add(ea, new Mark { Value = i });
            b.Add(eb, new Mark { Value = i });
            if (i % 3 == 0) { a.Destroy(ea); b.Destroy(eb); }
        }
        var la = new List<int>();
        var lb = new List<int>();
        foreach (var r in a.Query().With<Mark>().Build().Each<Mark>()) la.Add(r.C1.Value);
        foreach (var r in b.Query().With<Mark>().Build().Each<Mark>()) lb.Add(r.C1.Value);
        Assert.SequenceEqual(lb, la);
    }

    [Test]
    public static void VersionAdvances()
    {
        var w = new EntityWorld();
        long v0 = w.Version;
        Assert.Equal(v0 + 1, w.AdvanceVersion());
        Assert.Equal(v0 + 1, w.Version);
    }
}
