using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Chunk enumeration, residency unload and delta queries on <see cref="VoxelWorld"/>.</summary>
public sealed class VoxelEnumerationTests
{
    private const int SurfaceY = 10;

    /// <summary>Edits spread over several regions, including negative coordinates on both axes.</summary>
    private static readonly Int3[] Cells =
    {
        new Int3(0, 5, 0),
        new Int3(-1, 5, -1),
        new Int3(65, 5, 65),
        new Int3(300, 5, -300),
        new Int3(-300, 5, 300),
        new Int3(-700, 5, 40),
        new Int3(-700, 6, 41),
        new Int3(5000, 5, 5000),
    };

    /// <summary>Distinct chunk positions of <paramref name="cells"/>, sorted by key.</summary>
    private static ChunkPos[] ExpectedChunks(Int3[] cells, Func<ChunkPos, bool> keep)
    {
        var keys = new List<long>();
        foreach (Int3 cell in cells)
        {
            ChunkPos pos = WorldLayout.ChunkOf(cell);
            if (keep(pos) && !keys.Contains(pos.Key))
            {
                keys.Add(pos.Key);
            }
        }

        keys.Sort();
        var result = new ChunkPos[keys.Count];
        for (int i = 0; i < keys.Count; i++)
        {
            result[i] = ChunkPos.FromKey(keys[i]);
        }

        return result;
    }

    private static void AssertSequence(ChunkPos[] expected, List<ChunkPos> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i]);
        }
    }

    [Test]
    public void VoxelEnumPositionsSortedAndComplete()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        foreach (Int3 cell in Cells)
        {
            world.SetBlock(cell, f.PlankState);
        }

        var output = new List<ChunkPos>();
        int count = world.CopyChunkPositions(output);

        ChunkPos[] expected = ExpectedChunks(Cells, _ => true);
        Assert.Equal(expected.Length, count);
        AssertSequence(expected, output);
        for (int i = 1; i < output.Count; i++)
        {
            Assert.True(output[i - 1].Key < output[i].Key);
        }
    }

    [Test]
    public void VoxelEnumRegionFilter()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        foreach (Int3 cell in Cells)
        {
            world.SetBlock(cell, f.PlankState);
        }

        foreach (Int3 cell in Cells)
        {
            RegionPos region = WorldLayout.RegionOfCell(cell.X, cell.Z);
            var output = new List<ChunkPos>();
            int count = world.CopyChunkPositions(region, output);

            ChunkPos[] expected = ExpectedChunks(Cells, pos => WorldLayout.RegionOfChunk(pos) == region);
            Assert.Equal(expected.Length, count);
            AssertSequence(expected, output);
        }

        var unknown = new List<ChunkPos>();
        Assert.Equal(0, world.CopyChunkPositions(new RegionPos(9999, 9999), unknown));
        Assert.Equal(0, unknown.Count);
    }

    [Test]
    public void VoxelEnumHasDelta()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        Int3 cell = new Int3(-1, 5, -1);
        ChunkPos pos = WorldLayout.ChunkOf(cell);

        Assert.False(world.HasDelta(pos));
        world.SetBlock(cell, f.PlankState);
        Assert.True(world.HasDelta(pos));
        Assert.False(world.HasDelta(new ChunkPos(pos.X + 50, pos.Z + 50)));
    }

    [Test]
    public void VoxelEnumUnloadChunkRevertsToBase()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        Int3 cell = new Int3(-1, 5, -1);
        world.SetBlock(cell, f.PlankState);
        Assert.True(world.Cell(cell).Block == f.PlankState);
        world.Seal();

        world.UnloadChunk(WorldLayout.ChunkOf(cell));

        Assert.False(world.HasDelta(WorldLayout.ChunkOf(cell)));
        Assert.True(world.Cell(cell).Block.IsNone);
        Assert.True(world.Cell(cell).Material == f.Stone);
        Assert.True(world.Seal().IsEmpty);
    }

    [Test]
    public void VoxelEnumUnloadRegionRemovesOnlyThatRegion()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        foreach (Int3 cell in Cells)
        {
            world.SetBlock(cell, f.PlankState);
        }

        RegionPos target = WorldLayout.RegionOfCell(-700, 40);
        world.UnloadRegion(target);

        var remaining = new List<ChunkPos>();
        world.CopyChunkPositions(remaining);
        ChunkPos[] expected = ExpectedChunks(Cells, pos => WorldLayout.RegionOfChunk(pos) != target);
        AssertSequence(expected, remaining);
        Assert.True(world.Seal().IsEmpty == false);
        Assert.True(world.Cell(new Int3(-700, 5, 40)).Block.IsNone);
        Assert.True(world.Cell(new Int3(0, 5, 0)).Block == f.PlankState);
    }

    [Test]
    public void VoxelEnumCopyAllocatesNothingBeyondOutputGrowth()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        foreach (Int3 cell in Cells)
        {
            world.SetBlock(cell, f.PlankState);
        }

        using NoGcScope noGc = NoGcScope.Enter();
        // Warm the internal scratch buffer, then pre-size the output so it never grows.
        var warm = new List<ChunkPos>(64);
        world.CopyChunkPositions(warm);
        var output = new List<ChunkPos>(64);
        RegionPos region = WorldLayout.RegionOfCell(0, 0);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            output.Clear();
            world.CopyChunkPositions(output);
            output.Clear();
            world.CopyChunkPositions(region, output);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
    }
}
