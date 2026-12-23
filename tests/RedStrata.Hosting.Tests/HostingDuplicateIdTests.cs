using System.Collections.Generic;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Hosting.Tests;

/// <summary>Loading a saved region whose identities are already live must keep the live entity and skip the record.</summary>
public static class HostingDuplicateIdTests
{
    internal struct Pos
    {
        public int X;
        public int Y;
    }

    private static ComponentCodecRegistry MakeCodecs(bool withNetId)
    {
        var reg = new ComponentCodecRegistry();
        reg.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.Persistent));
        if (withNetId) reg.Register(ComponentCodec<NetId>.Blittable("netid", 1, ComponentCodecFlags.Persistent));
        reg.Freeze();
        return reg;
    }

    private static RegionPos RegionOf(EntityWorld w, Entity e) => new(0, 0);

    private static byte[] Save(EntityWorld w, ComponentCodecRegistry codecs)
    {
        using var bw = new ByteWriter();
        EntityPersistence.WriteRegion(w, codecs, new RegionPos(0, 0), RegionOf, bw);
        return bw.ToArray();
    }

    private static EntityLoadResult Load(byte[] section, EntityWorld dst, ComponentCodecRegistry codecs, List<string> diagnostics)
    {
        var r = new ByteReader(section);
        return EntityPersistence.ReadRegion(ref r, dst, codecs, diagnostics);
    }

    private static int CountPid(EntityWorld w, ulong pid)
    {
        int n = 0;
        foreach (var row in w.Query().Read<PersistentId>().Build().Each<PersistentId>())
            if (w.Get<PersistentId>(row.Entity).Value == pid) n++;
        return n;
    }

    /// <summary>A saved PersistentId that is already live is skipped; the live entity keeps its data.</summary>
    [Test]
    public static void HostingDuplicateIdPersistentIdKeepsLiveEntity()
    {
        var codecs = MakeCodecs(withNetId: false);
        var src = new EntityWorld();
        Entity saved = src.Create();
        src.Add(saved, new PersistentId(5));
        src.Add(saved, new Pos { X = 1, Y = 2 });
        byte[] section = Save(src, codecs);

        var dst = new EntityWorld();
        Entity live = dst.Create();
        dst.Add(live, new PersistentId(5));
        dst.Add(live, new Pos { X = 99, Y = 99 });

        var diagnostics = new List<string>();
        EntityLoadResult result = Load(section, dst, codecs, diagnostics);

        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, CountPid(dst, 5));
        Assert.True(dst.TryGetByPersistentId(5, out Entity found));
        Assert.True(found.Equals(live), "live entity must be kept");
        Assert.Equal(99, dst.Get<Pos>(live).X);
        Assert.Equal(1, diagnostics.Count);
    }

    /// <summary>A saved NetId held by a live entity is skipped; the record is rolled back and no partial entity remains.</summary>
    [Test]
    public static void HostingDuplicateIdNetIdCollisionRollsBack()
    {
        var codecs = MakeCodecs(withNetId: true);
        var src = new EntityWorld();
        Entity saved = src.Create();
        src.Add(saved, new PersistentId(7));
        src.Add(saved, new Pos { X = 3, Y = 4 });
        src.Add(saved, new NetId(42));
        byte[] section = Save(src, codecs);

        var dst = new EntityWorld();
        Entity live = dst.Create();
        dst.Add(live, new PersistentId(8));
        dst.Add(live, new NetId(42));

        EntityLoadResult result = Load(section, dst, codecs, new List<string>());

        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Components);
        Assert.Equal(0, CountPid(dst, 7));
        Assert.Equal(1, CountPid(dst, 8));
        Assert.True(dst.TryGetByNetId(42, out Entity owner));
        Assert.True(owner.Equals(live), "NetId must stay with the live entity");
    }
}
