using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

/// <summary>Columns that are solved on their own and joined at the borders give the light of the old solver.</summary>
public static class IsolatedSolveTests
{
    private static readonly WorldLayout Layout = new(-32, 32);

    [Test]
    public static void RandomWorldsEqualTheOldSolver()
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            var world = new Dictionary<Int3, ushort>();
            int density = random.Next(1, 9);
            var w = new FakeWorld((x, y, z) => world.TryGetValue(new Int3(x, y, z), out ushort m) ? m : Noise(x, y, z, seed, density));
            var f = new VoxelLightField(w, Layout, Props, new LightSettings());
            var waiting = new List<(int X, int Z)>();
            for (int i = 0; i < 16; i++)
            {
                waiting.Insert(random.Next(i + 1), ((i & 3) - 2, (i >> 2) - 2));
            }

            for (int i = 0; i < 700 || waiting.Count > 0; i++)
            {
                if (waiting.Count > 0 && random.Next(20) == 0)
                {
                    f.RequestColumn(waiting[^1].X, waiting[^1].Z);
                    waiting.RemoveAt(waiting.Count - 1);
                }

                var cell = new Int3(random.Next(-32, 32), random.Next(-32, 32), random.Next(-32, 32));
                int material = random.Next(8);
                world[cell] = (ushort)(material > 4 ? material + 95 : material);
                f.OnCellChanged(cell);
                int limit = random.Next(1, 4000);
                int used = f.Process(limit);
                Assert.True(used <= limit + ColumnSolver.SeedVisits, $"{used} visits of {limit}");
            }

            Finish(f);
            Compare(f, w, $"seed {seed}");
        }
    }

    [Test]
    public static void LandThatFillsACellPartlyLetsLightThrough()
    {
        // A wall over half a cell of land: light comes in under it, until an object closes the gap.
        ushort gap = 100;
        var w = new FakeWorld((x, y, z) => y < 0 ? (ushort)1 : x is < 4 and >= -4 && z is < 4 and >= -4 && y < 4
            ? (y == 0 && x == 3 && z == 0 ? gap : x is 3 or -4 || z is 3 or -4 || y == 3 ? (ushort)1 : (ushort)0)
            : (ushort)0);
        var f = new VoxelLightField(w, Layout, Props, new LightSettings());
        Request(f);
        Finish(f);
        Compare(f, w, "gap");
        Assert.Equal((14, 13), (f.LightAt(new Int3(3, 0, 0)) & 15, f.LightAt(new Int3(2, 0, 0)) & 15));
        foreach (ushort other in new ushort[] { 101, 100, 1, 102 })
        {
            gap = other;
            f.OnCellChanged(new Int3(3, 0, 0));
            Finish(f);
            Compare(f, w, $"gap {other}");
            Assert.Equal(other >= 100 && other != 101 ? 13 : 0, f.LightAt(new Int3(2, 0, 0)) & 15);
        }
    }

    [Test]
    public static void ManyEditsWhileAColumnIsSolved()
    {
        ushort roof = 1;
        var w = new FakeWorld((x, y, z) => y is >= 18 and <= 20 ? roof : (ushort)(y < 0 ? 1 : 0));
        var f = new VoxelLightField(w, Layout, Props, new LightSettings());
        Request(f);
        f.Process(256 * 64); // the cells of the first column are read, but not solved
        Assert.False(f.IsColumnLit(-2, -2));
        roof = 0;
        for (int i = 0; i < 3 * 256; i++) // more than are kept
        {
            f.OnCellChanged(new Int3(-32 + (i & 15), 20 - (i >> 8), -32 + ((i >> 4) & 15)));
        }

        Finish(f);
        Compare(f, w, "many edits");
    }

    [Test]
    public static void ColumnDroppedWhileItIsSolved()
    {
        ushort lamp = 3;
        var w = new FakeWorld((x, y, z) => (x, y, z) == (8, 10, 8) ? lamp : (ushort)(y < 0 ? 1 : 0));
        foreach (int visits in new[] { 1, 256 * 64, (256 * 64) + 1, (256 * 64) + ColumnSolver.SeedVisits + 5 })
        {
            lamp = 3;
            var f = new VoxelLightField(w, Layout, Props, new LightSettings());
            f.RequestColumn(0, 0);
            f.Process(visits);
            f.ReleaseColumn(0, 0);
            Assert.Equal(0, f.ColumnCount);
            lamp = 0;
            Request(f);
            f.RequestColumn(0, 0);
            Finish(f);
            Compare(f, w, $"dropped after {visits}");
        }
    }

    [Test]
    public static void ReusedColumnsAreClean()
    {
        ushort fill = 3;
        var w = new FakeWorld((x, y, z) => fill);
        var f = new VoxelLightField(w, Layout, Props, new LightSettings());
        for (int round = 0; round < 3; round++)
        {
            fill = 3;
            Request(f);
            f.Process(round == 1 ? 40_000 : int.MaxValue);
            f.DrainDirtySections(new List<Int3>());
            if (round == 2)
            {
                f.Clear();
            }

            for (int i = 0; i < 16; i++)
            {
                f.ReleaseColumn((i & 3) - 2, (i >> 2) - 2);
            }

            fill = 1;
            Request(f);
            Assert.Equal((0, false), (f.LightAt(new Int3(8, 8, 8)), f.IsColumnLit(0, 0)));
            Finish(f);
            Compare(f, w, $"round {round}");
            var dirty = new List<Int3>();
            f.DrainDirtySections(dirty);
            Assert.Equal(16 * 4, dirty.Count);
            f.Clear();
        }
    }

    [Test]
    public static void ColumnsDroppedAtAnyMomentAreNotLitLater()
    {
        bool lamps = true;
        var w = new FakeWorld((x, y, z) => !lamps ? (ushort)1 : (x, y, z) == (0, 0, 8) ? (ushort)3 : (ushort)0);
        var f = new VoxelLightField(w, Layout, Props, new LightSettings());
        for (int visits = 0; visits < 9000; visits += 37)
        {
            lamps = true;
            f.RequestColumn(0, 0);
            f.RequestColumn(-1, 0);
            f.Process((2 * ((256 * 64) + ColumnSolver.SeedVisits)) + visits); // around the moment when their light is joined
            f.ReleaseColumn(0, 0);
            f.ReleaseColumn(-1, 0);
            lamps = false;
            f.Process(100);
            f.RequestColumn(0, 0);
            f.RequestColumn(-1, 0);
            Assert.False(f.IsColumnLit(0, 0) || f.IsColumnLit(-1, 0), $"lit after {visits}");
            Finish(f);
            Assert.Equal((0, 0), (f.LightAt(new Int3(0, 0, 8)), f.LightAt(new Int3(-1, 0, 8))));
            f.Clear();
        }
    }

    /// <summary>Object 1 is a chest that lets no light through. Any other object is not seen by the light.</summary>
    private static LightProps Props(in CellInfo cell) => cell.ObjectId == 1 ? new LightProps(0, 15) : cell.Material.Value switch
    {
        1 => new LightProps(0, 15),
        2 => new LightProps(0, 2),
        3 => new LightProps(14, 0),
        4 => new LightProps(9, 15), // shines and lets nothing through
        _ => default,
    };

    private static ushort Noise(int x, int y, int z, int seed, int density)
    {
        int n = (int)((uint)((((x * 73856093) ^ (y * 19349663) ^ (z * 83492791)) + seed) * -1640531527) >> 16);
        return y > 12 + (n & 3) || n % 11 >= density ? (ushort)0 : n % 211 == 0 ? (ushort)3 : n % 197 == 0 ? (ushort)4 : (n & 0x700) switch { 0 => (ushort)2, 0x100 => (ushort)100, 0x200 => (ushort)101, 0x300 => (ushort)102, _ => (ushort)1 };
    }

    private static void Request(VoxelLightField f)
    {
        for (int i = 0; i < 16; i++)
        {
            f.RequestColumn((i & 3) - 2, (i >> 2) - 2);
        }
    }

    private static void Finish(VoxelLightField f)
    {
        while (f.Process(1 << 20) > 0)
        {
        }
    }

    private static void Compare(VoxelLightField f, FakeWorld w, string name)
    {
        Assert.Equal(0, f.OverflowCount);
        var reference = new ReferenceLightField(w, Layout, (in CellInfo c) => c is { Fill: not 0, ObjectId: not 1 } ? default : Props(in c), new LightSettings());
        for (int i = 0; i < 16; i++)
        {
            Assert.True(f.IsColumnLit((i & 3) - 2, (i >> 2) - 2), $"{name}: column {i} is not lit");
            reference.RequestColumn((i & 3) - 2, (i >> 2) - 2);
        }

        while (reference.Process(1 << 20) > 0)
        {
        }

        for (int y = Layout.MinY; y < Layout.MaxY; y++)
        {
            for (int z = -32; z < 32; z++)
            {
                for (int x = -32; x < 32; x++)
                {
                    var cell = new Int3(x, y, z);
                    byte expected = reference.LightAt(cell), found = f.LightAt(cell);
                    Assert.True(expected == found, $"{name}: {found:x2} instead of {expected:x2} at {cell}");
                }
            }
        }
    }
}
