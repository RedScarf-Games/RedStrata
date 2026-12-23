using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Allocation and equivalence checks for the voxel edit paths (SetSpan, Excavate, Fill, SetBlock, RevertColumn).</summary>
public sealed class VoxelAllocationTests
{
    private const int SurfaceY = 10;
    private const int Columns = 4;
    private const int YMin = 0;
    private const int YMax = 20;
    private const int WarmupEdits = 3000;
    private const int MeasuredEdits = 10_000;

    /// <summary>Deterministic edit driver: an LCG over ulong, so the same seed yields the same edit stream.</summary>
    private struct EditStream
    {
        private ulong _state;

        public EditStream(ulong seed) => _state = seed;

        public uint Next()
        {
            _state = _state * 6364136223846793005UL + 1442695040888963407UL;
            return (uint)(_state >> 33);
        }
    }

    private static void ApplyEdit(VoxelWorld world, VoxelFixture f, ref EditStream rng)
    {
        uint r = rng.Next();
        int x = (int)(r % Columns);
        int z = (int)((r >> 4) % Columns);
        int y = YMin + (int)((r >> 8) % (uint)(YMax - YMin + 1));
        var cell = new Int3(x, y, z);
        uint kind = (r >> 20) % 100;

        if (kind < 30)
        {
            MaterialId material = ((r >> 24) & 3) switch
            {
                0 => f.Stone,
                1 => f.Dirt,
                _ => MaterialId.Air,
            };
            MaterialId fluid = ((r >> 26) & 3) == 0 ? f.Water : MaterialId.Air;
            world.SetSpan(cell, material, fluid);
        }
        else if (kind < 55)
        {
            world.Excavate(cell);
        }
        else if (kind < 80)
        {
            world.Fill(cell, ((r >> 24) & 1) == 0 ? f.Stone : f.Dirt);
        }
        else if (kind < 98)
        {
            world.SetBlock(cell, ((r >> 24) & 1) == 0 ? f.PlankState : BlockStateId.None);
        }
        else
        {
            world.RevertColumn(x, z);
        }
    }

    private static void Run(VoxelWorld world, VoxelFixture f, ulong seed, int count)
    {
        var rng = new EditStream(seed);
        for (int i = 0; i < count; i++)
        {
            ApplyEdit(world, f, ref rng);
        }
    }

    private static void AssertSameWorld(VoxelWorld actual, VoxelWorld expected)
    {
        for (int x = 0; x < Columns; x++)
        {
            for (int z = 0; z < Columns; z++)
            {
                for (int y = YMin; y <= YMax; y++)
                {
                    var cell = new Int3(x, y, z);
                    Assert.Equal(expected.Cell(cell), actual.Cell(cell));
                }
            }
        }
    }

    [Test]
    public void VoxelAllocWarmEditsAllocateNothing()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY));
        var rng = new EditStream(0x5EED);

        using NoGcScope noGc = NoGcScope.Enter();
        // Warm-up touches the columns so chunk sections, overlay arena and scratch buffers reach steady size.
        for (int i = 0; i < WarmupEdits; i++)
        {
            ApplyEdit(world, f, ref rng);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < MeasuredEdits; i++)
        {
            ApplyEdit(world, f, ref rng);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0L, allocated);
    }

    [Test]
    public void VoxelAllocWarmedWorldMatchesFreshReference()
    {
        var f = new VoxelFixture();
        const ulong seed = 0xC0FFEE;

        VoxelWorld warmed = f.NewWorld(Fixed.FromCells(SurfaceY));
        Run(warmed, f, seed, WarmupEdits + MeasuredEdits);

        VoxelWorld reference = f.NewWorld(Fixed.FromCells(SurfaceY));
        Run(reference, f, seed, WarmupEdits + MeasuredEdits);

        AssertSameWorld(warmed, reference);
    }
}
