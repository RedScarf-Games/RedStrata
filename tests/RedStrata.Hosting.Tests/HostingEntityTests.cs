using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Testing;

namespace RedStrata.Hosting.Tests;

/// <summary>Region-scoped persistence of entities via <see cref="EntityPersistence"/>.</summary>
public static class HostingEntityTests
{
    internal struct Pos
    {
        public int X;
        public int Y;
    }

    internal struct Vel
    {
        public int Dx;
        public int Dy;
    }

    internal struct Mark
    {
        public int Value;
    }

    private static ComponentCodecRegistry MakeCodecs()
    {
        var reg = new ComponentCodecRegistry();
        reg.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.Persistent));
        reg.Register(ComponentCodec<Vel>.Blittable("vel", 1, ComponentCodecFlags.Persistent));
        reg.Register(ComponentCodec<Mark>.Blittable("mark", 1, ComponentCodecFlags.None));
        reg.Freeze();
        return reg;
    }

    /// <summary>Region is derived from the PersistentId: ids 1-10 -> region 0, 11-20 -> region 1, and so on.</summary>
    private static RegionPos RegionOf(EntityWorld w, Entity e) =>
        new((int)((w.Get<PersistentId>(e).Value - 1) / 10), 0);

    private static Entity Make(EntityWorld w, ulong pid, int seed)
    {
        Entity e = w.Create();
        w.Add(e, new PersistentId(pid));
        w.Add(e, new Pos { X = (int)pid + seed, Y = seed * 3 });
        w.Add(e, new Vel { Dx = seed, Dy = -seed });
        w.Add(e, new Mark { Value = seed });
        return e;
    }

    private static EntityWorld Populate(int count)
    {
        var w = new EntityWorld();
        for (int i = 0; i < count; i++) Make(w, (ulong)i + 1, i);
        return w;
    }

    private static byte[] Save(EntityWorld w, ComponentCodecRegistry codecs, RegionPos region)
    {
        using var bw = new ByteWriter();
        EntityPersistence.WriteRegion(w, codecs, region, RegionOf, bw);
        return bw.ToArray();
    }

    private static int CountRegion(EntityWorld w, RegionPos region)
    {
        int n = 0;
        foreach (var row in w.Query().Read<PersistentId>().Build().Each<PersistentId>())
            if (RegionOf(w, row.Entity).Equals(region)) n++;
        return n;
    }

    private static int CountAll(EntityWorld w)
    {
        int n = 0;
        foreach (var row in w.Query().Read<PersistentId>().Build().Each<PersistentId>())
            n++;
        return n;
    }

    [Test]
    public static void RoundTripFiftyEntitiesIntoFreshWorld()
    {
        var codecs = MakeCodecs();
        EntityWorld src = Populate(50);
        var sections = new List<byte[]>();
        for (int x = 0; x < 5; x++) sections.Add(Save(src, codecs, new RegionPos(x, 0)));

        var dst = new EntityWorld();
        int loaded = 0;
        foreach (byte[] section in sections)
        {
            var r = new ByteReader(section);
            EntityLoadResult result = EntityPersistence.ReadRegion(ref r, dst, codecs, null);
            loaded += result.Entities;
            Assert.Equal(0, result.Skipped);
            r.ExpectEnd();
        }

        Assert.Equal(50, loaded);
        Assert.Equal(50, CountAll(dst));
        for (ulong pid = 1; pid <= 50; pid++)
        {
            Assert.True(dst.TryGetByPersistentId(pid, out Entity e));
            int seed = (int)pid - 1;
            Pos pos = dst.Get<Pos>(e);
            Assert.Equal((int)pid + seed, pos.X);
            Assert.Equal(seed * 3, pos.Y);
            Assert.True(dst.Has<Vel>(e));
            Assert.False(dst.Has<Mark>(e));
        }
    }

    [Test]
    public static void WriteIsDeterministic()
    {
        var codecs = MakeCodecs();
        var forward = new EntityWorld();
        var backward = new EntityWorld();
        for (int i = 0; i < 30; i++) Make(forward, (ulong)i + 1, i);
        for (int i = 29; i >= 0; i--) Make(backward, (ulong)i + 1, i);

        RegionPos region = new(0, 0);
        byte[] a = Save(forward, codecs, region);
        byte[] b = Save(backward, codecs, region);
        Assert.SequenceEqual(a, b);
        Assert.SequenceEqual(a, Save(forward, codecs, region));
    }

    [Test]
    public static void UnknownCodecIsSkippedWithDiagnostic()
    {
        var codecs = MakeCodecs();
        EntityWorld src = Populate(3);
        byte[] section = Save(src, codecs, new RegionPos(0, 0));

        var other = new ComponentCodecRegistry();
        other.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.Persistent));
        other.Register(ComponentCodec<Mark>.Blittable("mark", 1, ComponentCodecFlags.Persistent));
        other.Freeze();

        // Reader registry lacks "vel": those components must be skipped, with diagnostics.
        var dst = new EntityWorld();
        var diagnostics = new List<string>();
        var r = new ByteReader(section);
        EntityLoadResult result = EntityPersistence.ReadRegion(ref r, dst, other, diagnostics);

        Assert.Equal(3, result.Skipped);
        Assert.Equal(3, diagnostics.Count);
        Assert.True(diagnostics[0].Contains("vel"));
        Assert.True(dst.TryGetByPersistentId(1, out Entity e));
        Assert.True(dst.Has<Pos>(e));
        Assert.False(dst.Has<Vel>(e));
    }

    [Test]
    public static void NewerCodecVersionIsSkippedWithDiagnostic()
    {
        var codecs = MakeCodecs();
        byte[] section = Save(Populate(2), codecs, new RegionPos(0, 0));

        var older = new ComponentCodecRegistry();
        older.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.Persistent));
        older.Register(ComponentCodec<Vel>.Blittable("vel", 0, ComponentCodecFlags.Persistent));
        older.Freeze();

        var dst = new EntityWorld();
        var diagnostics = new List<string>();
        var r = new ByteReader(section);
        EntityLoadResult result = EntityPersistence.ReadRegion(ref r, dst, older, diagnostics);

        Assert.Equal(2, result.Skipped);
        Assert.Equal(2, diagnostics.Count);
        Assert.True(dst.TryGetByPersistentId(1, out Entity e));
        Assert.True(dst.Has<Pos>(e));
        Assert.False(dst.Has<Vel>(e));
    }

    [Test]
    public static void TruncatedPayloadThrowsAndLeavesWorldUnchanged()
    {
        var codecs = MakeCodecs();
        byte[] section = Save(Populate(5), codecs, new RegionPos(0, 0));
        Assert.True(section.Length > 0);

        for (int cut = 0; cut < section.Length; cut++)
        {
            var dst = new EntityWorld();
            Entity sentinel = Make(dst, 999, 7);
            int before = CountAll(dst);

            byte[] truncated = new byte[cut];
            Array.Copy(section, truncated, cut);
            Assert.Throws<WireFormatException>(() =>
            {
                var r = new ByteReader(truncated);
                EntityPersistence.ReadRegion(ref r, dst, codecs, null);
            }, $"cut at {cut}");

            Assert.Equal(before, CountAll(dst));
            Assert.True(dst.IsAlive(sentinel));
            Assert.Equal(7, dst.Get<Mark>(sentinel).Value);
            Assert.False(dst.TryGetByPersistentId(1, out _));
        }
    }

    [Test]
    public static void PersistentIdCollisionKeepsLiveEntity()
    {
        // A live entity is authoritative: a stale saved copy with the same PersistentId is skipped, not merged.
        var codecs = MakeCodecs();
        byte[] section = Save(Populate(1), codecs, new RegionPos(0, 0));

        var dst = new EntityWorld();
        Entity existing = Make(dst, 1, 42);
        dst.Set(existing, new Vel { Dx = 9, Dy = 9 });
        Pos before = dst.Get<Pos>(existing);

        var r = new ByteReader(section);
        var diagnostics = new List<string>();
        EntityPersistence.ReadRegion(ref r, dst, codecs, diagnostics);

        Assert.True(dst.TryGetByPersistentId(1, out Entity e));
        Assert.True(e.Equals(existing));
        Assert.Equal(before.X, dst.Get<Pos>(e).X);
        Assert.Equal(9, dst.Get<Vel>(e).Dx);
        Assert.Equal(42, dst.Get<Mark>(e).Value);
        Assert.True(diagnostics.Count > 0);
    }

    [Test]
    public static void RemoveRegionEntitiesRemovesOnlyThatRegion()
    {
        var codecs = MakeCodecs();
        EntityWorld w = Populate(30);
        Assert.Equal(10, CountRegion(w, new RegionPos(0, 0)));

        int regionOneBefore = CountRegion(w, new RegionPos(1, 0));
        EntityPersistence.RemoveRegionEntities(w, new RegionPos(0, 0), RegionOf);

        Assert.Equal(0, CountRegion(w, new RegionPos(0, 0)));
        Assert.Equal(regionOneBefore, CountRegion(w, new RegionPos(1, 0)));
        Assert.Equal(20, CountAll(w));
        Assert.False(w.TryGetByPersistentId(1, out _));
        Assert.True(w.TryGetByPersistentId(11, out _));
    }

    [Test]
    public static void MalformedCountIsRejectedBeforeMutation()
    {
        var codecs = MakeCodecs();
        byte[] section = Save(Populate(2), codecs, new RegionPos(0, 0));
        // Bytes 0-1 are the format version, 2 is the varint entity count, then 8 bytes of PersistentId,
        // then a u32 component count. Corrupt the component count to an absurd value.
        int countOffset = 2 + 1 + 8;
        section[countOffset] = 0xFF;
        section[countOffset + 1] = 0xFF;
        section[countOffset + 2] = 0xFF;
        section[countOffset + 3] = 0x7F;

        var dst = new EntityWorld();
        Entity sentinel = Make(dst, 999, 7);
        Assert.Throws<WireFormatException>(() =>
        {
            var r = new ByteReader(section);
            EntityPersistence.ReadRegion(ref r, dst, codecs, null);
        });
        Assert.Equal(1, CountAll(dst));
        Assert.True(dst.IsAlive(sentinel));
    }
}
