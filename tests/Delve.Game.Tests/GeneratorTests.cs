using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;

namespace Delve.Game.Tests;

/// <summary>Tests for the Strata Delve world generator.</summary>
public sealed class GeneratorTests
{
    [Test]
    public void SameSeedProducesSameCells()
    {
        using DelveGame a = TestWorld.Open(42);
        using DelveGame b = TestWorld.Open(42);
        for (int x = -8; x <= 8; x += 2)
        for (int z = -8; z <= 8; z += 2)
        for (int y = -60; y <= 100; y += 4)
        {
            var c = new Int3(x, y, z);
            Assert.Equal(a.World.Voxels.Cell(c).Material.Value, b.World.Voxels.Cell(c).Material.Value, $"cell {c}");
        }
    }

    [Test]
    public void ThreeByThreeChunkRegionHashIsStablePerSeed()
    {
        using DelveGame a = TestWorld.Open(2024);
        using DelveGame b = TestWorld.Open(2024);
        using DelveGame c = TestWorld.Open(2025);
        ulong ha = RegionHash(a, -16, -16, 32, -64, 100);
        ulong hb = RegionHash(b, -16, -16, 32, -64, 100);
        ulong hc = RegionHash(c, -16, -16, 32, -64, 100);
        Assert.Equal(ha, hb, "same seed must give identical cells");
        Assert.True(ha != hc, "different seeds must differ");
    }

    /// <summary>Saves hold only the changed cells and are refused for another key, so neither may change without the other.</summary>
    [Test]
    public void KeyAndCellsStayTheSameForOldSaves()
    {
        GeneratorKey key = new DelveGenerator().Key;
        Assert.Equal("delve:strata", key.Name);
        Assert.Equal(2, key.Version);
        using DelveGame g = TestWorld.Open(20261219);
        Assert.Equal(2650333469861134824UL, RegionHash(g, -48, -48, 96, -64, 100), "cells");
    }

    /// <summary>The same for whole columns near the origin, around the Ember Heart and at the far corners of the world.</summary>
    [Test]
    public void ColumnsOfOtherSeedsStayTheSame()
    {
        Assert.Equal(10767810190645941277UL, ColumnHash(0), "seed 0");
        Assert.Equal(6473334054814637604UL, ColumnHash(987654321987), "seed 987654321987");
        Assert.Equal(11065249947043562018UL, ColumnHash(ulong.MaxValue), "largest seed");
    }

    private static ulong ColumnHash(ulong seed)
    {
        WorldLayout layout = WorldLayout.Standard;
        GeneratedField field = GenerationGraph.Create(new DelveGenerator(), seed, layout, new MaterialRegistry());
        Int3 heart = DelveGenerator.EmberHeartPosition(seed);
        var chunks = new List<ChunkPos> { new(67108800, -67108800), new(-67108800, 67108800) };
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
        {
            chunks.Add(new ChunkPos(x, z));
            chunks.Add(new ChunkPos((heart.X >> 4) + x, (heart.Z >> 4) + z));
        }

        ulong hash = 0;
        ColumnSample sample = default;
        foreach (ChunkPos chunk in chunks)
        for (int i = 0; i < 256; i++)
        {
            int x = (chunk.X * 16) + (i & 15), z = (chunk.Z * 16) + (i >> 4);
            field.SampleColumn(x, z, ref sample);
            for (int y = layout.MinY; y < layout.MaxY; y++)
            {
                hash = Hash64.Finalize(hash ^ field.MaterialAt(x, y, z, in sample).Value) + 1;
            }
        }

        return hash;
    }

    [Test]
    public void DifferentSeedsProduceDifferentSurfaces()
    {
        using DelveGame a = TestWorld.Open(1);
        using DelveGame b = TestWorld.Open(987654321UL);
        bool differs = false;
        for (int x = 0; x < 32 && !differs; x++)
        for (int z = 0; z < 32 && !differs; z++)
        {
            if (TopSolid(a, x, z) != TopSolid(b, x, z)) differs = true;
        }
        Assert.True(differs, "seeds should produce different terrain");
    }

    [Test]
    public void StrataAppearInDepthOrder()
    {
        using DelveGame g = TestWorld.Open(7);
        DelveMaterials m = g.Materials;
        int last = -1;
        for (int y = -60; y <= 18; y++)
        {
            MaterialId id = g.World.Voxels.Cell(new Int3(5, y, 5)).Material;
            int rank = Rank(m, id);
            if (rank < 0) continue;
            Assert.True(rank >= last, $"stratum order broken at y={y}");
            last = rank;
        }
    }

    [Test]
    public void OresStayInTheirDepthRanges()
    {
        using DelveGame g = TestWorld.Open(99);
        DelveMaterials m = g.Materials;
        int coal = 0, copper = 0, iron = 0, ember = 0;
        for (int x = 0; x < 64; x++)
        for (int z = 0; z < 64; z++)
        for (int y = -64; y <= 100; y++)
        {
            MaterialId id = g.World.Voxels.Cell(new Int3(x, y, z)).Material;
            if (id == m.Material(BlockKind.CoalOre)) { coal++; Assert.True(y >= 0 && y <= 80, $"coal at y={y}"); }
            else if (id == m.Material(BlockKind.CopperOre)) { copper++; Assert.True(y >= -20 && y <= 50, $"copper at y={y}"); }
            else if (id == m.Material(BlockKind.IronOre)) { iron++; Assert.True(y >= -50 && y <= 10, $"iron at y={y}"); }
            else if (id == m.EmberOre) { ember++; Assert.True(y >= -64 && y <= -30, $"ember at y={y}"); }
        }
        Assert.True(coal > 0, "coal expected");
        Assert.True(copper > 0, "copper expected");
        Assert.True(iron > 0, "iron expected");
        Console.WriteLine($"ore counts in 64x64: coal {coal} copper {copper} iron {iron} ember {ember}");
    }

    [Test]
    public void CavesExistAndBedrockFloorIsIntact()
    {
        using DelveGame g = TestWorld.Open(5);
        int caveAir = 0;
        for (int x = 20; x < 84; x++)
        for (int z = 20; z < 84; z++)
        {
            Assert.True(g.World.Voxels.Cell(new Int3(x, -64, z)).Material == g.Materials.Bedrock, $"bedrock at {x},{z}");
            for (int y = -62; y <= -59; y++)
            {
                Int3 c = new(x, y, z);
                if (Math.Abs(x - DelveGenerator.EmberHeartPosition(5).X) > 9 || Math.Abs(z - DelveGenerator.EmberHeartPosition(5).Z) > 9)
                {
                    Assert.True(g.World.Voxels.Cell(c).Material != MaterialId.Air, $"floor zone carved at {c}");
                }
            }
            for (int y = -50; y < 40; y++)
            {
                if (g.World.Voxels.Cell(new Int3(x, y, z)).Material == MaterialId.Air) caveAir++;
            }
        }
        Assert.True(caveAir > 200, "expected caves, air cells: " + caveAir);
    }

    [Test]
    public void EmberHeartChamberExists()
    {
        foreach (ulong seed in new ulong[] { 5, 77, 123456 })
        {
            using DelveGame g = TestWorld.Open(seed);
            Int3 p = DelveGenerator.EmberHeartPosition(seed);
            Assert.True(Math.Abs(p.X) <= 64 && Math.Abs(p.Z) <= 64 && p.Y == -58, "heart position " + p);
            Assert.True(g.World.Voxels.Cell(p).Material == g.Materials.Material(BlockKind.EmberHeart), "heart block at " + p);
            Assert.True(g.World.Voxels.Cell(new Int3(p.X, p.Y - 1, p.Z)).Material == g.Materials.Basalt, "pedestal");
            Assert.True(g.World.Voxels.Cell(new Int3(p.X + 2, p.Y, p.Z)).Material == MaterialId.Air, "air beside heart");
            Assert.True(g.World.Voxels.Cell(new Int3(p.X, p.Y + 2, p.Z - 2)).Material == MaterialId.Air, "air above heart");
            Assert.True(g.World.Voxels.Cell(new Int3(p.X - 3, p.Y - 3, p.Z)).Material == g.Materials.Material(BlockKind.Lava), "lava ring");
            int hearts = 0;
            for (int x = p.X - 10; x <= p.X + 10; x++)
            for (int z = p.Z - 10; z <= p.Z + 10; z++)
            for (int y = -64; y <= -50; y++)
            {
                if (g.World.Voxels.Cell(new Int3(x, y, z)).Material == g.Materials.Material(BlockKind.EmberHeart)) hearts++;
            }
            Assert.Equal(1, hearts, "exactly one heart near the chamber");
        }
    }

    [Test]
    public void SpawnColumnIsSolidGround()
    {
        for (ulong seed = 1; seed <= 6; seed++)
        {
            using DelveGame g = TestWorld.Open(seed);
            for (int x = -5; x <= 5; x++)
            for (int z = -5; z <= 5; z++)
            {
                int top = TopSolid(g, x, z);
                for (int y = top - 10; y <= top; y++)
                {
                    Assert.True(g.World.Voxels.Solid(new Int3(x, y, z)), $"cave under spawn at {x},{y},{z} seed {seed}");
                }
            }
        }
    }

    [Test]
    public void TreesCrossingChunkBordersAreOrderIndependent()
    {
        using DelveGame a = TestWorld.Open(31);
        using DelveGame b = TestWorld.Open(31);
        // a: chunk (1,0) then (2,0); b: the reverse. Compare the cells around the shared border at x = 32.
        ulong ha1 = RegionHash(a, 16, 16, 16, 60, 95);
        ulong ha2 = RegionHash(a, 32, 16, 16, 60, 95);
        ulong hb2 = RegionHash(b, 32, 16, 16, 60, 95);
        ulong hb1 = RegionHash(b, 16, 16, 16, 60, 95);
        Assert.Equal(ha1, hb1, "chunk A");
        Assert.Equal(ha2, hb2, "chunk B");

        int logs = 0, leavesNearBorder = 0;
        for (int x = 24; x < 40; x++)
        for (int z = -48; z < 64; z++)
        for (int y = 60; y < 95; y++)
        {
            MaterialId id = a.World.Voxels.Cell(new Int3(x, y, z)).Material;
            if (id == a.Materials.Material(BlockKind.Log)) logs++;
            else if (id == a.Materials.Material(BlockKind.Leaves) && (x == 31 || x == 32)) leavesNearBorder++;
        }
        Assert.True(logs > 0, "expected trees");
        Assert.True(leavesNearBorder > 0, "expected foliage on both sides of the chunk border");
    }

    [Test]
    public void ReportsChunkGenerationTime()
    {
        using DelveGame g = TestWorld.Open(11);
        var sw = Stopwatch.StartNew();
        RegionHash(g, 160, 160, 48, -64, 192);
        sw.Stop();
        Console.WriteLine($"generation: {sw.Elapsed.TotalMilliseconds / 9.0:F1} ms per chunk column (full height, via Cell reads)");
        Assert.True(sw.Elapsed.TotalSeconds < 60, "generation far too slow");
    }

    private static ulong RegionHash(DelveGame g, int x0, int z0, int size, int y0, int y1)
    {
        var bytes = new byte[size * size * (y1 - y0 + 1) * 2];
        int n = 0;
        for (int x = x0; x < x0 + size; x++)
        for (int z = z0; z < z0 + size; z++)
        for (int y = y0; y <= y1; y++)
        {
            ushort v = g.World.Voxels.Cell(new Int3(x, y, z)).Material.Value;
            bytes[n++] = (byte)v;
            bytes[n++] = (byte)(v >> 8);
        }
        return XxHash64.Compute(bytes);
    }

    private static int TopSolid(DelveGame g, int x, int z)
    {
        for (int y = 191; y >= -63; y--)
            if (g.World.Voxels.Solid(new Int3(x, y, z))) return y;
        return int.MinValue;
    }

    private static int Rank(DelveMaterials m, MaterialId id)
    {
        if (id == m.Bedrock) return 0;
        if (id == m.Basalt) return 1;
        if (id == m.Slate) return 2;
        if (id == m.Limestone) return 3;
        if (id == m.Sandstone) return 4;
        return -1;
    }
}
