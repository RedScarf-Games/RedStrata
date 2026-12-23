using System;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests;

/// <summary>Component codecs (blittable and explicit versioned) and the codec registry.</summary>
public static class CodecTests
{
    /// <summary>Versioned test component: v1 stored only Value, v2 adds Bonus.</summary>
    internal struct Score
    {
        public int Value;
        public int Bonus;
    }

    private static ComponentCodec<Score> ScoreCodec(ushort version) =>
        new("score", version, ComponentCodecFlags.Persistent,
            static (in Score s, ByteWriter w) =>
            {
                w.WriteI32(s.Value);
                w.WriteI32(s.Bonus);
            },
            static (ref ByteReader r, ushort v) =>
            {
                Score s = default;
                s.Value = r.ReadI32();
                s.Bonus = v >= 2 ? r.ReadI32() : 0;
                return s;
            });

    [Test]
    public static void CodecBlittableRoundTripIntoAnotherWorld()
    {
        var codec = ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.Replicated);
        using var writer = new ByteWriter();

        var a = new EntityWorld();
        Entity ea = a.Create();
        a.Add(ea, new Pos(1.5, -2.25));
        codec.Write(a, ea, writer);

        var b = new EntityWorld();
        Entity eb = b.Create();
        var reader = new ByteReader(writer.WrittenSpan);
        codec.Read(b, eb, ref reader, codec.Version);

        Assert.True(reader.End, "all bytes consumed");
        Assert.True(codec.Has(b, eb), "component added");
        Pos p = b.Get<Pos>(eb);
        Assert.Equal(1.5, p.X);
        Assert.Equal(-2.25, p.Y);
    }

    [Test]
    public static void CodecExplicitReadsV1DataWithV2Codec()
    {
        // Write a v1 payload: only Value is present.
        using var writer = new ByteWriter();
        writer.WriteI32(7);

        var codec = ScoreCodec(2);
        var w = new EntityWorld();
        Entity e = w.Create();
        var reader = new ByteReader(writer.WrittenSpan);
        codec.Read(w, e, ref reader, 1);

        Assert.True(reader.End, "v1 payload fully consumed");
        Score s = w.Get<Score>(e);
        Assert.Equal(7, s.Value);
        Assert.Equal(0, s.Bonus);
    }

    [Test]
    public static void CodecReadingNewerVersionThrows()
    {
        var codec = ScoreCodec(1);
        var w = new EntityWorld();
        Entity e = w.Create();
        byte[] payload = { 1, 0, 0, 0, 0, 0, 0, 0 };
        Assert.Throws<WireFormatException>(() =>
        {
            var reader = new ByteReader(payload);
            codec.Read(w, e, ref reader, 2);
        });
        Assert.False(codec.Has(w, e), "no component added on failed read");
    }

    [Test]
    public static void RegistryFreezeSortsByNameAndAssignsIds()
    {
        var reg = new ComponentCodecRegistry();
        reg.Register(ComponentCodec<Pos>.Blittable("zeta", 1, ComponentCodecFlags.None));
        reg.Register(ComponentCodec<Vel>.Blittable("alpha", 1, ComponentCodecFlags.None));
        reg.Freeze();

        Assert.True(reg.IsFrozen, "frozen");
        Assert.Equal(2, reg.Count);
        Assert.Equal("alpha", reg[0].Name);
        Assert.Equal("zeta", reg[1].Name);
        Assert.True(reg.TryGetId("alpha", out int aid), "alpha found");
        Assert.Equal(0, aid);
        Assert.False(reg.TryGetId("missing", out _), "unknown name not found");
    }

    [Test]
    public static void RegistryIdsStableRegardlessOfRegistrationOrder()
    {
        var r1 = new ComponentCodecRegistry();
        r1.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.None));
        r1.Register(ComponentCodec<Vel>.Blittable("vel", 1, ComponentCodecFlags.None));
        r1.Register(ComponentCodec<Mark>.Blittable("mark", 1, ComponentCodecFlags.None));
        r1.Freeze();

        var r2 = new ComponentCodecRegistry();
        r2.Register(ComponentCodec<Mark>.Blittable("mark", 1, ComponentCodecFlags.None));
        r2.Register(ComponentCodec<Vel>.Blittable("vel", 1, ComponentCodecFlags.None));
        r2.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.None));
        r2.Freeze();

        foreach (string name in new[] { "mark", "pos", "vel" })
        {
            Assert.True(r1.TryGetId(name, out int id1), "r1 has " + name);
            Assert.True(r2.TryGetId(name, out int id2), "r2 has " + name);
            Assert.Equal(id1, id2, "same id for " + name);
        }
        Assert.Equal(r1.SchemaHash, r2.SchemaHash, "schema hash independent of order");
    }

    [Test]
    public static void RegistrySchemaHashTracksVersionAndFlags()
    {
        ulong Hash(ushort version, ComponentCodecFlags flags)
        {
            var reg = new ComponentCodecRegistry();
            reg.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.None));
            reg.Register(ComponentCodec<Vel>.Blittable("vel", version, flags));
            reg.Freeze();
            return reg.SchemaHash;
        }

        ulong baseline = Hash(1, ComponentCodecFlags.None);
        Assert.Equal(baseline, Hash(1, ComponentCodecFlags.None), "same set gives same hash");
        Assert.NotEqual(baseline, Hash(2, ComponentCodecFlags.None), "version change changes hash");
        Assert.NotEqual(baseline, Hash(1, ComponentCodecFlags.Persistent), "flag change changes hash");
    }

    [Test]
    public static void RegistryDuplicateNameThrows()
    {
        var reg = new ComponentCodecRegistry();
        reg.Register(ComponentCodec<Pos>.Blittable("dup", 1, ComponentCodecFlags.None));
        Assert.Throws<ArgumentException>(() =>
            reg.Register(ComponentCodec<Vel>.Blittable("dup", 1, ComponentCodecFlags.None)));
    }

    [Test]
    public static void RegistryRegisterAfterFreezeThrows()
    {
        var reg = new ComponentCodecRegistry();
        reg.Register(ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.None));
        reg.Freeze();
        Assert.Throws<InvalidOperationException>(() =>
            reg.Register(ComponentCodec<Vel>.Blittable("vel", 1, ComponentCodecFlags.None)));
    }

    [Test]
    public static void CodecHasAndRemove()
    {
        var codec = ComponentCodec<Pos>.Blittable("pos", 1, ComponentCodecFlags.None);
        var w = new EntityWorld();
        Entity e = w.Create();
        Assert.False(codec.Has(w, e), "absent initially");
        w.Add(e, new Pos(3, 4));
        Assert.True(codec.Has(w, e), "present after add");
        codec.Remove(w, e);
        Assert.False(codec.Has(w, e), "absent after remove");
        codec.Remove(w, e);
        Assert.False(codec.Has(w, e), "remove is idempotent");
    }
}
