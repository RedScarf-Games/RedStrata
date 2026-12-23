using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

public sealed class ChunkSerializerTests
{
    private const int SurfaceY = 10;

    private static VoxelWorld NewWorld(VoxelFixture f) => f.NewWorld(Fixed.FromCells(SurfaceY));

    private static byte[] Encode(ChunkSnapshot snapshot)
    {
        using var w = new ByteWriter();
        ChunkSerializer.Write(snapshot, w);
        return w.ToArray();
    }

    private static ChunkSnapshot Capture(VoxelWorld world, ChunkPos pos)
    {
        SnapshotSet set = world.CaptureSnapshots(pos);
        if (!set.TryGet(pos, out ChunkSnapshot? snapshot) || snapshot == null)
        {
            Assert.Fail("chunk snapshot missing for " + pos);
        }
        return snapshot!;
    }

    private static void Install(VoxelWorld target, ChunkPos pos, byte[] data)
    {
        var r = new ByteReader(data);
        ChunkSerializer.Read(ref r, target, pos);
    }

    private static void ExpectWireFormat(VoxelWorld target, ChunkPos pos, byte[] data)
    {
        var r = new ByteReader(data);
        try
        {
            ChunkSerializer.Read(ref r, target, pos);
        }
        catch (WireFormatException)
        {
            return;
        }
        Assert.Fail("expected WireFormatException");
    }

    /// <summary>Populates chunk (0,0) with overlay, blocks and objects in every layer.</summary>
    private static VoxelWorld RichWorld(VoxelFixture f, bool reversed)
    {
        VoxelWorld world = NewWorld(f);
        world.SetColumn(3, 4, new[]
        {
            TerrainSpan.Make(0, 6, f.Dirt, default),
            TerrainSpan.Make(8, 12, f.Stone, f.Water),
        });
        if (!reversed)
        {
            world.SetBlock(new Int3(2, 5, 2), f.PlankState);
            world.SetBlock(new Int3(15, 40, 0), f.PlankState);
            world.AddObject(new Int3(1, 20, 9), 42);
            world.AddObject(new Int3(7, 3, 7), 5);
        }
        else
        {
            world.SetBlock(new Int3(15, 40, 0), f.PlankState);
            world.SetBlock(new Int3(2, 5, 2), f.PlankState);
            world.AddObject(new Int3(7, 3, 7), 5);
            world.AddObject(new Int3(1, 20, 9), 42);
        }
        return world;
    }

    /// <summary>Writes the chunk header (version, position, zero stamps, section count).</summary>
    private static void WriteHeader(ByteWriter w, int x, int z, int sectionCount)
    {
        w.WriteU8(ChunkSerializer.FormatVersion);
        w.WriteI32(x);
        w.WriteI32(z);
        for (int i = 0; i < 4; i++)
        {
            w.WriteU64(0);
        }
        w.WriteVarI32(WorldLayout.Standard.MinY / WorldLayout.SectionHeight);
        w.WriteVarU32((uint)sectionCount);
    }

    [Test]
    public void ChunkSerializerRoundTripPreservesDeltaAndBytes()
    {
        var f = new VoxelFixture();
        VoxelWorld source = RichWorld(f, reversed: false);
        var pos = new ChunkPos(0, 0);
        ChunkSnapshot snapshot = Capture(source, pos);
        byte[] bytes = Encode(snapshot);

        VoxelWorld target = NewWorld(f);
        Install(target, pos, bytes);
        ChunkSnapshot restored = Capture(target, pos);

        Assert.False(ChunkSerializer.IsEmpty(restored));
        Assert.Equal(snapshot.Objects.Length, restored.Objects.Length);
        Assert.Equal(snapshot.Stamp(ChunkLayers.Blocks), restored.Stamp(ChunkLayers.Blocks));
        Assert.Equal(snapshot.Stamp(ChunkLayers.Objects), restored.Stamp(ChunkLayers.Objects));
        Assert.Equal(snapshot.Stamp(ChunkLayers.Terrain), restored.Stamp(ChunkLayers.Terrain));
        Assert.True(snapshot.HasOverlay(3 + 4 * 16) && restored.HasOverlay(3 + 4 * 16));
        Assert.SequenceEqual(snapshot.Spans(3 + 4 * 16).ToArray(), restored.Spans(3 + 4 * 16).ToArray());
        Assert.Equal(snapshot.BlockAt(2, 5, 2), restored.BlockAt(2, 5, 2));
        Assert.Equal(snapshot.BlockAt(15, 40, 0), restored.BlockAt(15, 40, 0));
        Assert.SequenceEqual(bytes, Encode(restored));
    }

    [Test]
    public void ChunkSerializerEmptyChunkIsEmptyAndRoundTrips()
    {
        var f = new VoxelFixture();
        VoxelWorld target = NewWorld(f);
        var pos = new ChunkPos(0, 0);

        // Header-only payload: no sections, no objects, no overlay records, zero stamps.
        using var w = new ByteWriter();
        WriteHeader(w, pos.X, pos.Z, target.Layout.SectionCount);
        w.WriteVarU32(0);
        w.WriteVarU32(0);
        w.WriteVarU32(0);
        byte[] bytes = w.ToArray();

        var r = new ByteReader(bytes);
        ChunkSerializer.Read(ref r, target, pos);
        r.ExpectEnd();

        SnapshotSet after = target.CaptureSnapshots(pos);
        Assert.True(!after.TryGet(pos, out ChunkSnapshot? restored) || restored == null || ChunkSerializer.IsEmpty(restored));
    }

    [Test]
    public void ChunkSerializerNegativeChunkCoordinatesRoundTrip()
    {
        var f = new VoxelFixture();
        VoxelWorld source = NewWorld(f);
        source.SetBlock(new Int3(-1, 5, -1), f.PlankState);
        source.AddObject(new Int3(-3, 20, -2), 9);
        var pos = new ChunkPos(-1, -1);
        byte[] bytes = Encode(Capture(source, pos));

        VoxelWorld target = NewWorld(f);
        Install(target, pos, bytes);
        ChunkSnapshot restored = Capture(target, pos);
        Assert.Equal(1, restored.Objects.Length);
        Assert.SequenceEqual(bytes, Encode(restored));
    }

    [Test]
    public void ChunkSerializerBytesAreDeterministicAcrossEditOrder()
    {
        var f = new VoxelFixture();
        var pos = new ChunkPos(0, 0);
        byte[] a = Encode(Capture(RichWorld(f, reversed: false), pos));
        byte[] b = Encode(Capture(RichWorld(f, reversed: true), pos));
        Assert.SequenceEqual(a, b);
    }

    [Test]
    public void ChunkSerializerTruncationAtEveryOffsetThrowsWireFormat()
    {
        var f = new VoxelFixture();
        var pos = new ChunkPos(0, 0);
        byte[] bytes = Encode(Capture(RichWorld(f, reversed: false), pos));
        for (int length = 0; length < bytes.Length; length++)
        {
            byte[] truncated = bytes[..length];
            ExpectWireFormat(NewWorld(f), pos, truncated);
        }
    }

    [Test]
    public void ChunkSerializerHugeCountsThrowWireFormat()
    {
        var f = new VoxelFixture();
        var pos = new ChunkPos(0, 0);
        VoxelWorld target = NewWorld(f);
        int sections = target.Layout.SectionCount;

        using (var w = new ByteWriter())
        {
            WriteHeader(w, 0, 0, sections);
            w.WriteVarU32(uint.MaxValue);
            ExpectWireFormat(target, pos, w.ToArray());
        }
        using (var w = new ByteWriter())
        {
            WriteHeader(w, 0, 0, sections);
            w.WriteVarU32(0);
            w.WriteVarU32(uint.MaxValue);
            ExpectWireFormat(target, pos, w.ToArray());
        }
        using (var w = new ByteWriter())
        {
            WriteHeader(w, 0, 0, sections);
            w.WriteVarU32(0);
            w.WriteVarU32(0);
            w.WriteVarU32(uint.MaxValue);
            ExpectWireFormat(target, pos, w.ToArray());
        }
    }

    [Test]
    public void ChunkSerializerBadPaletteIndexThrowsWireFormat()
    {
        var f = new VoxelFixture();
        var pos = new ChunkPos(0, 0);
        VoxelWorld target = NewWorld(f);
        using var w = new ByteWriter();
        WriteHeader(w, 0, 0, target.Layout.SectionCount);
        w.WriteVarU32(1);                       // one present section
        w.WriteVarU32(0);                       // section 0
        w.WriteU8(2);                           // 2 bits for a 3-entry palette
        w.WriteVarU32(3);
        w.WriteU16(f.PlankState.Value);
        w.WriteU16(f.PlankState.Value);
        w.WriteU16(f.PlankState.Value);
        w.WriteBytes(FilledBytes((4096 * 2 + 7) / 8, 0xFF));
        ExpectWireFormat(target, pos, w.ToArray());
    }

    [Test]
    public void ChunkSerializerOverlappingSpansThrowWireFormat()
    {
        var f = new VoxelFixture();
        var pos = new ChunkPos(0, 0);
        VoxelWorld target = NewWorld(f);
        using var w = new ByteWriter();
        WriteHeader(w, 0, 0, target.Layout.SectionCount);
        w.WriteVarU32(0);                       // no block sections
        w.WriteVarU32(0);                       // no objects
        w.WriteVarU32(1);                       // one overlay record
        w.WriteU8(0);                           // column 0
        w.WriteVarU32(2);
        w.WriteI16(0);  w.WriteI16(10); w.WriteU16(f.Stone.Value); w.WriteU16(0);
        w.WriteI16(5);  w.WriteI16(15); w.WriteU16(f.Stone.Value); w.WriteU16(0);
        ExpectWireFormat(target, pos, w.ToArray());
    }

    [Test]
    public void ChunkSerializerWrongChunkPosThrowsWireFormat()
    {
        var f = new VoxelFixture();
        VoxelWorld source = RichWorld(f, reversed: false);
        byte[] bytes = Encode(Capture(source, new ChunkPos(0, 0)));
        ExpectWireFormat(NewWorld(f), new ChunkPos(1, 0), bytes);
    }

    private static byte[] FilledBytes(int count, byte value)
    {
        var bytes = new byte[count];
        Array.Fill(bytes, value);
        return bytes;
    }
}
