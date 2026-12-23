using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Chunk version 3: the layout of version 2 with the fills behind it.</summary>
public sealed class ChunkFillFormatTests
{
    private static readonly ChunkPos Pos = new(-1, 2);

    private static VoxelWorld NewWorld(LandFixture land) => new(WorldLayout.Standard, land.Registry, new DuneField(land));

    private static byte[] Encode(VoxelWorld world)
    {
        Assert.True(world.CaptureSnapshots(Pos).TryGet(Pos, out ChunkSnapshot? snapshot) && snapshot is not null, "no snapshot");
        using var w = new ByteWriter();
        ChunkSerializer.Write(snapshot!, w);
        return w.ToArray();
    }

    private static void Read(VoxelWorld target, byte[] data)
    {
        var r = new ByteReader(data);
        ChunkSerializer.Read(ref r, target, Pos);
        r.ExpectEnd();
    }

    private static bool Fails(LandFixture land, byte[] data)
    {
        try
        {
            Read(NewWorld(land), data);
            return false;
        }
        catch (WireFormatException)
        {
            return true;
        }
    }

    private static VoxelWorld Edited(LandFixture land, ulong seed, int edits)
    {
        VoxelWorld world = NewWorld(land);
        for (int i = 0; i < edits; i++)
        {
            ulong roll = Hash64.Mix(seed, i);
            int x = Pos.X * 16 + (int)(roll & 15);
            int z = Pos.Z * 16 + (int)(roll >> 4 & 15);
            world.SetSurface(x, z, new Fixed((int)(roll >> 8 & 0x1FFF) - 2048), (roll >> 30 & 1) == 0 ? land.Sand : land.Snow);
        }
        return world;
    }

    /// <summary>
    /// Version 2 with one column: stone below, then sand with an open top, then a gap and a second pair of sand and stone.
    /// Spans 0 stone, 1 sand (open), 2 sand (covered by 3), 3 snow (open).
    /// </summary>
    private static ByteWriter FourSpans(LandFixture land, byte version)
    {
        var w = new ByteWriter();
        w.WriteU8(version);
        w.WriteI32(Pos.X);
        w.WriteI32(Pos.Z);
        for (int i = 0; i < 4; i++) w.WriteU64(0);
        w.WriteVarI32(WorldLayout.Standard.MinY / WorldLayout.SectionHeight);
        w.WriteVarU32((uint)WorldLayout.Standard.SectionCount);
        w.WriteVarU32(0);
        w.WriteVarU32(0);
        w.WriteVarU32(1);
        w.WriteU8(5);
        w.WriteVarU32(4);
        Span(w, 0, 4, land.Stone);
        Span(w, 4, 6, land.Sand);
        Span(w, 9, 11, land.Sand);
        Span(w, 11, 12, land.Snow);
        return w;
    }

    private static void Span(ByteWriter w, int bottom, int top, MaterialId material)
    {
        w.WriteI16((short)bottom);
        w.WriteI16((short)top);
        w.WriteU16(material.Value);
        w.WriteU16(0);
    }

    private static byte[] WithFills(LandFixture land, uint count, params (uint Step, byte Fill)[] fills)
    {
        using ByteWriter w = FourSpans(land, ChunkSerializer.FillFormatVersion);
        w.WriteVarU32(count);
        foreach ((uint step, byte fill) in fills)
        {
            w.WriteVarU32(step);
            w.WriteU8(fill);
        }
        return w.ToArray();
    }

    [Test]
    public void ChunkFillsRoundTripToTheSameBytesAndCells()
    {
        var land = new LandFixture();
        for (ulong seed = 1; seed <= 8; seed++)
        {
            VoxelWorld source = Edited(land, seed, 40 * (int)seed);
            byte[] bytes = Encode(source);
            Assert.Equal(ChunkSerializer.FillFormatVersion, bytes[0]);

            VoxelWorld target = NewWorld(land);
            Read(target, bytes);
            Assert.SequenceEqual(bytes, Encode(target));
            for (int x = Pos.X * 16; x < Pos.X * 16 + 16; x++)
            {
                for (int z = Pos.Z * 16; z < Pos.Z * 16 + 16; z++)
                {
                    for (int y = -12; y < 30; y++)
                    {
                        CellInfo a = source.Cell(new Int3(x, y, z));
                        CellInfo b = target.Cell(new Int3(x, y, z));
                        Assert.True(a.Material == b.Material && a.Fluid == b.Fluid && a.Fill == b.Fill, $"seed {seed}, cell {x},{y},{z}");
                    }
                }
            }
        }
    }

    [Test]
    public void AChunkOfFullCellsStaysVersion2()
    {
        var land = new LandFixture();
        VoxelWorld world = NewWorld(land);
        world.SetColumn(Pos.X * 16 + 5, Pos.Z * 16, new[] { TerrainSpan.Make(0, 6, land.Sand, default) });
        Assert.Equal(ChunkSerializer.FormatVersion, Encode(world)[0]);

        world.SetColumn(Pos.X * 16 + 5, Pos.Z * 16, new[] { TerrainSpan.Make(0, 6, land.Sand, default).WithFill(100) });
        Assert.Equal(ChunkSerializer.FillFormatVersion, Encode(world)[0]);

        world.SetColumn(Pos.X * 16 + 5, Pos.Z * 16, new[] { TerrainSpan.Make(0, 6, land.Sand, default) });
        Assert.Equal(ChunkSerializer.FormatVersion, Encode(world)[0]);
    }

    [Test]
    public void FillsAreReadFromTheDocumentedBytes()
    {
        var land = new LandFixture();
        VoxelWorld world = NewWorld(land);
        byte[] bytes = WithFills(land, 2, (2, 64), (2, 255));
        Read(world, bytes);
        int x = Pos.X * 16 + 5;
        int z = Pos.Z * 16;
        Assert.Equal((byte)64, world.Cell(new Int3(x, 5, z)).Fill);
        Assert.Equal((byte)0, world.Cell(new Int3(x, 4, z)).Fill);
        Assert.Equal((byte)0, world.Cell(new Int3(x, 10, z)).Fill);
        Assert.Equal((byte)255, world.Cell(new Int3(x, 11, z)).Fill);
        Assert.SequenceEqual(bytes, Encode(world));
    }

    [Test]
    public void WrongFillsThrowWireFormat()
    {
        var land = new LandFixture();
        Assert.True(Fails(land, WithFills(land, 0)), "version 3 without fills");
        Assert.True(Fails(land, WithFills(land, 1, (0, 9))), "step 0");
        Assert.True(Fails(land, WithFills(land, 2, (2, 9), (0, 9))), "the same span twice");
        Assert.True(Fails(land, WithFills(land, 1, (5, 9))), "span out of range");
        Assert.True(Fails(land, WithFills(land, 2, (2, 9), (uint.MaxValue, 9))), "step that would wrap");
        Assert.True(Fails(land, WithFills(land, 1, (2, 0))), "fill 0");
        Assert.True(Fails(land, WithFills(land, 1, (1, 9))), "stone covered by sand");
        Assert.True(Fails(land, WithFills(land, 1, (3, 9))), "sand covered by snow");
        Assert.True(Fails(land, WithFills(land, uint.MaxValue, (2, 9))), "huge count");
        Assert.True(Fails(land, WithFills(land, 5, (2, 9), (2, 9))), "more fills than spans");
        using ByteWriter none = FourSpans(land, ChunkSerializer.FillFormatVersion);
        Assert.True(Fails(land, none.ToArray()), "no fills at all");
        using ByteWriter newer = FourSpans(land, ChunkSerializer.FillFormatVersion + 1);
        Assert.True(Fails(land, newer.ToArray()), "unknown version");
    }

    [Test]
    public void CutAndChangedFillChunksNeverThrowAnythingElse()
    {
        var land = new LandFixture();
        byte[] bytes = Encode(Edited(land, 3, 30));
        for (int length = 0; length < bytes.Length; length++)
        {
            Assert.True(Fails(land, bytes[..length]), "cut at " + length);
        }

        for (int i = 0; i < 4000; i++)
        {
            ulong roll = Hash64.Mix(99, i);
            byte[] changed = (byte[])bytes.Clone();
            changed[(int)(roll % (ulong)bytes.Length)] ^= (byte)(1 + (roll >> 32) % 255);
            VoxelWorld target = NewWorld(land);
            try
            {
                Read(target, changed);
            }
            catch (WireFormatException)
            {
                continue;
            }
            // What was accepted is a valid chunk: it is written as the same bytes again.
            Assert.SequenceEqual(changed, Encode(target));
        }
    }
}
