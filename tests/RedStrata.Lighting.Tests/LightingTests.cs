using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

public static class LightingTests
{
    private static readonly WorldLayout Layout = new WorldLayout(0, 64);

    private static VoxelLightField Make(FakeWorld w, WorldLayout? layout = null, LightSettings? s = null) =>
        new VoxelLightField(w, layout ?? Layout, FakeWorld.Props, s ?? new LightSettings());

    private static void Solve(VoxelLightField f, params (int, int)[] columns)
    {
        foreach ((int cx, int cz) in columns) f.RequestColumn(cx, cz);
        f.Process(int.MaxValue);
    }

    private static ushort SealedCave(int x, int y, int z, int xMax, int torchX, int torchZ)
    {
        bool inside = x >= 0 && x <= xMax && z >= 0 && z <= 15 && y >= 20 && y < 30;
        if (x == torchX && y == 25 && z == torchZ) return 2;
        return inside ? (ushort)0 : (ushort)1;
    }

    [Test]
    public static void OpenSkyIsFifteenDownToGround()
    {
        var f = Make(new FakeWorld((x, y, z) => y < 32 ? (ushort)1 : (ushort)0));
        Solve(f, (0, 0));
        Assert.True(f.IsColumnLit(0, 0));
        Assert.Equal(15, f.SkyLight(new Int3(3, 63, 3)));
        Assert.Equal(15, f.SkyLight(new Int3(3, 32, 3)));
        Assert.Equal(0, f.SkyLight(new Int3(3, 31, 3)));
        Assert.Equal((byte)0x0F, f.LightAt(new Int3(3, 64, 3)));
        Assert.Equal((byte)0, f.LightAt(new Int3(3, -1, 3)));
    }

    [Test]
    public static void CaveUnderRoofIsDark()
    {
        var f = Make(new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, -1, -1)));
        Solve(f, (0, 0));
        Assert.Equal((byte)0, f.LightAt(new Int3(8, 25, 8)));
    }

    [Test]
    public static void TorchFallsOffAndRemovalRestoresDarkness()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, 8, 8));
        var f = Make(w);
        Solve(f, (0, 0));
        Assert.Equal(14, f.BlockLight(new Int3(8, 25, 8)));
        Assert.Equal(13, f.BlockLight(new Int3(9, 25, 8)));
        Assert.Equal(13, f.BlockLight(new Int3(8, 25, 7)));
        Assert.Equal(1, f.BlockLight(new Int3(1, 25, 2)));
        Assert.Equal(0, f.BlockLight(new Int3(0, 25, 2)));
        w.Material = (x, y, z) => SealedCave(x, y, z, 15, -1, -1);
        f.OnCellChanged(new Int3(8, 25, 8));
        f.Process(int.MaxValue);
        for (int x = 0; x < 16; x++)
            for (int z = 0; z < 16; z++)
                Assert.Equal(0, f.BlockLight(new Int3(x, 25, z)));
    }

    [Test]
    public static void PlacingTorchIncrementally()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, -1, -1));
        var f = Make(w);
        Solve(f, (0, 0));
        w.Material = (x, y, z) => SealedCave(x, y, z, 15, 8, 8);
        f.OnCellChanged(new Int3(8, 25, 8));
        f.Process(int.MaxValue);
        Assert.Equal(14, f.BlockLight(new Int3(8, 25, 8)));
        Assert.Equal(12, f.BlockLight(new Int3(10, 25, 8)));
    }

    [Test]
    public static void PlacingBlockOverHoleCutsSkylight()
    {
        var w = new FakeWorld((x, y, z) => y < 32 && !(x == 5 && z == 5 && y >= 20) ? (ushort)1 : (ushort)0);
        var f = Make(w);
        Solve(f, (0, 0));
        Assert.Equal(15, f.SkyLight(new Int3(5, 21, 5)));
        w.Material = (x, y, z) => (y < 32 && !(x == 5 && z == 5 && y >= 20)) || (x == 5 && z == 5 && y == 32) ? (ushort)1 : (ushort)0;
        f.OnCellChanged(new Int3(5, 32, 5));
        f.Process(int.MaxValue);
        Assert.Equal(0, f.SkyLight(new Int3(5, 21, 5)));
        Assert.Equal(15, f.SkyLight(new Int3(5, 33, 5)));
        // Removing it again restores the shaft.
        w.Material = (x, y, z) => y < 32 && !(x == 5 && z == 5 && y >= 20) ? (ushort)1 : (ushort)0;
        f.OnCellChanged(new Int3(5, 32, 5));
        f.Process(int.MaxValue);
        Assert.Equal(15, f.SkyLight(new Int3(5, 21, 5)));
    }

    [Test]
    public static void LightCrossesColumnBorderInBothSolveOrders()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 31, 15, 8));
        var f = Make(w);
        Solve(f, (0, 0));
        Solve(f, (1, 0));
        Assert.Equal(14, f.BlockLight(new Int3(15, 25, 8)));
        Assert.Equal(13, f.BlockLight(new Int3(16, 25, 8)));
        Assert.Equal(12, f.BlockLight(new Int3(17, 25, 8)));

        var g = Make(w);
        Solve(g, (1, 0), (0, 0));
        Assert.Equal(13, g.BlockLight(new Int3(16, 25, 8)));
        Assert.Equal(12, g.BlockLight(new Int3(17, 25, 8)));
    }

    private static byte[] Snapshot(VoxelLightField f)
    {
        var data = new byte[32 * 64 * 16];
        int i = 0;
        for (int x = 0; x < 32; x++)
            for (int y = 0; y < 64; y++)
                for (int z = 0; z < 16; z++)
                    data[i++] = f.LightAt(new Int3(x, y, z));
        return data;
    }

    [Test]
    public static void SmallBudgetResumesToSameResult()
    {
        var w = new FakeWorld((x, y, z) => x < 20 && y < 24 ? (ushort)1 : SealedCave(x, y, z, 31, 15, 8) == 2 ? (ushort)2 : (ushort)0);
        var big = Make(w);
        Solve(big, (0, 0), (1, 0));
        var small = Make(w);
        small.RequestColumn(0, 0);
        small.RequestColumn(1, 0);
        int calls = 0;
        int used;
        do { used = small.Process(50); calls++; } while (used > 0 && calls < 1_000_000);
        Assert.True(calls > 5, "budget should split work");
        Assert.True(small.IsAreaLit(0, 0) == false);
        Assert.True(small.IsColumnLit(0, 0) && small.IsColumnLit(1, 0));
        Assert.SequenceEqual(Snapshot(big), Snapshot(small));
    }

    [Test]
    public static void DirtySectionsReportedOnceWithBorderNeighbours()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 31, -1, -1));
        var f = Make(w);
        Solve(f, (0, 0), (1, 0));
        var list = new List<Int3>();
        Assert.True(f.DrainDirtySections(list) > 0);
        list.Clear();
        Assert.Equal(0, f.DrainDirtySections(list));
        w.Material = (x, y, z) => SealedCave(x, y, z, 31, 15, 8);
        f.OnCellChanged(new Int3(15, 25, 8));
        f.Process(int.MaxValue);
        int n = f.DrainDirtySections(list);
        Assert.Equal(list.Count, n);
        Assert.True(list.Contains(new Int3(0, 1, 0)));
        Assert.True(list.Contains(new Int3(1, 1, 0)));
        var set = new HashSet<Int3>(list);
        Assert.Equal(list.Count, set.Count);
    }

    [Test]
    public static void OneCellMarksExactlyTheSectionsItTouches()
    {
        // Solid rock, where a lamp lights only its own cell. Sections -1 to 1 exist vertically.
        var w = new FakeWorld((x, y, z) => 1);
        var f = Make(w, new WorldLayout(-16, 32));
        for (int cz = -2; cz <= 2; cz++)
            for (int cx = -2; cx <= 2; cx++)
                f.RequestColumn(cx, cz);
        f.Process(int.MaxValue);
        var list = new List<Int3>();
        f.DrainDirtySections(list);

        Check(new Int3(8, 8, 8), new Int3(0, 0, 0), new Int3(0, 0, 0)); // inside
        Check(new Int3(1, 14, 1), new Int3(0, 0, 0), new Int3(0, 0, 0));
        Check(new Int3(-8, -8, -8), new Int3(-1, -1, -1), new Int3(-1, -1, -1));
        Check(new Int3(0, 8, 8), new Int3(-1, 0, 0), new Int3(0, 0, 0)); // faces
        Check(new Int3(8, 15, 8), new Int3(0, 0, 0), new Int3(0, 1, 0));
        Check(new Int3(-8, 8, -1), new Int3(-1, 0, -1), new Int3(-1, 0, 0));
        Check(new Int3(15, 8, 15), new Int3(0, 0, 0), new Int3(1, 0, 1)); // edges
        Check(new Int3(-16, 0, 8), new Int3(-2, -1, 0), new Int3(-1, 0, 0));
        Check(new Int3(15, 15, 15), new Int3(0, 0, 0), new Int3(1, 1, 1)); // corners
        Check(new Int3(-1, -1, -1), new Int3(-1, -1, -1), new Int3(0, 0, 0));
        Check(new Int3(-16, 16, 16), new Int3(-2, 0, 0), new Int3(-1, 1, 1));
        Check(new Int3(8, -16, 8), new Int3(0, -1, 0), new Int3(0, -1, 0)); // bottom and top of the world
        Check(new Int3(-1, -16, 0), new Int3(-1, -1, -1), new Int3(0, -1, 0));
        Check(new Int3(8, 31, 8), new Int3(0, 1, 0), new Int3(0, 1, 0));
        Check(new Int3(16, 31, 15), new Int3(0, 1, 0), new Int3(1, 1, 1));

        void Check(Int3 lamp, Int3 min, Int3 max)
        {
            for (int i = 0; i < 2; i++)
            {
                bool on = i == 0;
                w.Material = (x, y, z) => on && new Int3(x, y, z) == lamp ? (ushort)2 : (ushort)1;
                f.OnCellChanged(lamp);
                f.Process(int.MaxValue);
                Assert.Equal(on ? 14 : 0, f.BlockLight(lamp), lamp.ToString());
                list.Clear();
                f.DrainDirtySections(list);
                Assert.Equal((max.X - min.X + 1) * (max.Y - min.Y + 1) * (max.Z - min.Z + 1), list.Count, lamp.ToString());
                Assert.Equal(list.Count, new HashSet<Int3>(list).Count);
                foreach (Int3 s in list)
                    Assert.True(s.X >= min.X && s.X <= max.X && s.Y >= min.Y && s.Y <= max.Y && s.Z >= min.Z && s.Z <= max.Z, $"{s} for {lamp}");
            }
        }
    }

    [Test]
    public static void MissingNeighbourColumnsAreNotReported()
    {
        var w = new FakeWorld((x, y, z) => 1);
        var f = Make(w);
        Solve(f, (0, 0));
        var list = new List<Int3>();
        f.DrainDirtySections(list);
        list.Clear();
        w.Material = (x, y, z) => x == 0 && y == 16 && z == 0 ? (ushort)2 : (ushort)1;
        f.OnCellChanged(new Int3(0, 16, 0));
        f.Process(int.MaxValue);
        Assert.Equal(2, f.DrainDirtySections(list));
    }

    /// <summary>Steps that fall into the reading of a column that was requested while the solver was idle.</summary>
    private const int LinesPerColumn = 256;

    [Test]
    public static void ColumnIsReadInSmallSteps()
    {
        var f = Make(new FakeWorld((x, y, z) => y < 100 ? (ushort)1 : (ushort)0), new WorldLayout(0, 256));
        f.RequestColumn(0, 0);
        for (int i = 0; i < LinesPerColumn; i++)
        {
            Assert.Equal(256, f.Process(1)); // one vertical line
            Assert.False(f.IsColumnLit(0, 0));
        }

        while (f.Process(1) > 0)
        {
        }

        Assert.True(f.IsColumnLit(0, 0));
        Assert.Equal(15, f.SkyLight(new Int3(3, 100, 3)));
    }

    [Test]
    public static void EditsAndReleasesInAHalfReadColumnGiveTheSameLight()
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            var cells = new Dictionary<Int3, ushort>();
            var w = new FakeWorld((x, y, z) => cells.TryGetValue(new Int3(x, y, z), out ushort m) ? m
                : y < 20 + ((x * 5 ^ z) & 7) || (y is > 40 and < 44 && (x & 15) > 3) ? (ushort)1 : (ushort)0);
            var f = Make(w);
            for (int cz = -1; cz <= 1; cz++)
            {
                for (int cx = -1; cx <= 1; cx++)
                {
                    f.RequestColumn(cx, cz);
                    if (random.Next(2) == 0)
                    {
                        // Released half read, with edits before, between and after, and requested again.
                        Steps(random.Next(LinesPerColumn));
                        f.ReleaseColumn(cx, cz);
                        Edit(cx, cz);
                        Steps(random.Next(2));
                        f.RequestColumn(cx, cz);
                    }

                    for (int i = 0; i < 40; i++)
                    {
                        Steps(random.Next(12));
                        Edit(cx, cz); // in the column that is being read, or that has just been solved
                        Edit(random.Next(-1, 2), random.Next(-1, 2));
                    }

                    while (f.Process(random.Next(1, 300)) > 0)
                    {
                        if (random.Next(40) == 0) Edit(cx, cz);
                    }
                }
            }

            var fresh = Make(w);
            for (int cz = -1; cz <= 1; cz++)
                for (int cx = -1; cx <= 1; cx++)
                    fresh.RequestColumn(cx, cz);
            fresh.Process(int.MaxValue);
            for (int x = -16; x < 32; x++)
                for (int y = 0; y < 64; y++)
                    for (int z = -16; z < 32; z++)
                        Assert.True(fresh.LightAt(new Int3(x, y, z)) == f.LightAt(new Int3(x, y, z)), $"seed {seed}: {x}, {y}, {z}");

            void Steps(int count)
            {
                for (int i = 0; i < count; i++) f.Process(1);
            }

            void Edit(int cx, int cz)
            {
                var cell = new Int3((cx * 16) + random.Next(16), random.Next(64), (cz * 16) + random.Next(16));
                foreach ((Int3 old, ushort material) in cells)
                {
                    if (material == 2 && old.X >> 4 == cx && old.Z >> 4 == cz && random.Next(3) == 0)
                    {
                        cell = old; // a lamp that may have been read already
                        break;
                    }
                }

                cells[cell] = (ushort)random.Next(3); // air, rock or lamp
                f.OnCellChanged(cell);
            }
        }
    }

    [Test]
    public static void ReadingAColumnAllocatesNothing()
    {
        var w = new FakeWorld((x, y, z) => y == 5 ? (ushort)2 : (ushort)1);
        var f = Make(w);
        Solve(f, (0, 0));
        f.RequestColumn(1, 0);
        using NoGcScope noGc = NoGcScope.Enter();
        f.Process(1);
        f.OnCellChanged(new Int3(16, 5, 0));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            f.Process(1);
            f.OnCellChanged(new Int3(16 + (i & 15), 5, 0));
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.False(f.IsColumnLit(1, 0));
    }

    [Test]
    public static void ProcessAllocatesNothingAfterWarmup()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, -1, -1));
        var f = Make(w);
        Solve(f, (0, 0));
        var list = new List<Int3>();
        Func<int, int, int, ushort> on = (x, y, z) => SealedCave(x, y, z, 15, 8, 8);
        Func<int, int, int, ushort> off = (x, y, z) => SealedCave(x, y, z, 15, -1, -1);
        var cell = new Int3(8, 25, 8); // its light reaches the borders of the section
        using NoGcScope noGc = NoGcScope.Enter();
        for (int i = 0; i < 2; i++)
        {
            w.Material = on; f.OnCellChanged(cell); f.Process(int.MaxValue);
            w.Material = off; f.OnCellChanged(cell); f.Process(int.MaxValue);
        }

        f.DrainDirtySections(list);
        list.Clear();
        w.Material = on;
        long before = GC.GetAllocatedBytesForCurrentThread();
        f.OnCellChanged(cell);
        f.Process(int.MaxValue);
        w.Material = off;
        f.OnCellChanged(cell);
        f.Process(int.MaxValue);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }

    [Test]
    public static void NegativeColumnsAndAreaLit()
    {
        var w = new FakeWorld((x, y, z) => y == 25 && x == -1 && z == -1 ? (ushort)2 : (ushort)1);
        var f = Make(w);
        Solve(f, (-1, -1));
        Assert.Equal(14, f.BlockLight(new Int3(-1, 25, -1)));
        Assert.False(f.IsAreaLit(-1, -1));
        for (int dz = -2; dz <= 0; dz++)
            for (int dx = -2; dx <= 0; dx++)
                f.RequestColumn(dx, dz);
        f.Process(int.MaxValue);
        Assert.True(f.IsAreaLit(-1, -1));
        f.ReleaseColumn(0, 0);
        Assert.False(f.IsAreaLit(-1, -1));
        Assert.Equal((byte)0x0F, f.LightAt(new Int3(0, 25, 0)));
        Assert.Equal(8, f.ColumnCount);
    }

    [Test]
    public static void MaxColumnsCapsRequests()
    {
        var f = Make(new FakeWorld((x, y, z) => 0), null, new LightSettings(2, 1 << 12));
        f.RequestColumn(0, 0); f.RequestColumn(1, 0); f.RequestColumn(2, 0);
        Assert.Equal(2, f.ColumnCount);
    }

    [Test]
    public static void FirstSolveDoesNotNeedTheSharedQueue()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, 8, 8));
        var f = Make(w, null, new LightSettings(16, 64));
        Solve(f, (0, 0));
        Assert.True(f.IsColumnLit(0, 0));
        Assert.Equal(14, f.BlockLight(new Int3(8, 25, 8)));
        Assert.Equal(0, f.OverflowCount);
    }

    [Test]
    public static void EditWhileAColumnIsSolvedAgainAfterAnOverflow()
    {
        int overflows = 0;
        for (int visits = 0; visits < 26_000; visits += 200)
        {
            bool second = false;
            Func<int, int, int, ushort> dark = (x, y, z) => SealedCave(x, y, z, 15, -1, -1);
            Func<int, int, int, ushort> lamp = (x, y, z) => (x, y, z) == (4, 5, 4) && second ? (ushort)2 : SealedCave(x, y, z, 15, 8, 8);
            var w = new FakeWorld(dark);
            var f = Make(w, null, new LightSettings(16, 64));
            Solve(f, (0, 0));
            w.Material = lamp;
            f.OnCellChanged(new Int3(8, 25, 8));
            f.Process(visits + 1);
            second = true;
            f.OnCellChanged(new Int3(4, 5, 4));
            f.Process(int.MaxValue);
            Assert.Equal((14, 14), (f.BlockLight(new Int3(8, 25, 8)), f.BlockLight(new Int3(4, 5, 4))), $"after {visits}");
            overflows += f.OverflowCount;
        }

        Assert.True(overflows > 0);
    }

    [Test]
    public static void LeavesInTheTopLayerAreTheSameWheneverTheyGrow()
    {
        for (int visits = 0; visits < 26_000; visits += 1000)
        {
            bool open = true;
            var w = new FakeWorld((x, y, z) => y == Layout.MaxY - 1 && !(open && (x, z) == (8, 8)) ? (ushort)1 : (ushort)0);
            var f = new VoxelLightField(w, Layout, (in CellInfo c) => new LightProps(0, (byte)(2 * c.Material.Value)), new LightSettings());
            f.RequestColumn(0, 0);
            f.Process(visits + 1);
            open = false;
            f.OnCellChanged(new Int3(8, Layout.MaxY - 1, 8));
            f.Process(int.MaxValue);
            Assert.Equal(0, f.LightAt(new Int3(8, Layout.MaxY - 1, 8)), $"after {visits}");
        }
    }

    [Test]
    public static void ColumnSolvedAgainMarksTheSectionsAroundIt()
    {
        var f = Make(new FakeWorld((x, y, z) => 1));
        Solve(f, (0, 0), (1, 1), (2, 1));
        var dirty = new List<Int3>();
        f.DrainDirtySections(dirty);
        f.ReleaseColumn(1, 1);
        f.RequestColumn(1, 1);
        f.Process(int.MaxValue);
        dirty.Clear();
        f.DrainDirtySections(dirty);
        Assert.Equal(3 * Layout.SectionCount, dirty.Count);
    }

    private static void AssertSameLight(VoxelLightField actual, VoxelLightField expected)
    {
        for (int x = 0; x < 32; x++)
            for (int y = 18; y < 32; y++)
                for (int z = 0; z < 16; z++)
                {
                    var c = new Int3(x, y, z);
                    Assert.Equal(expected.BlockLight(c), actual.BlockLight(c));
                    Assert.Equal(expected.SkyLight(c), actual.SkyLight(c));
                }
    }

    [Test]
    public static void RepeatedOverflowsInSameColumnStillRelight()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, -1, -1));
        var f = Make(w, null, new LightSettings(16, 64));
        Solve(f, (0, 0));

        w.Material = (x, y, z) => SealedCave(x, y, z, 15, 8, 8);
        f.OnCellChanged(new Int3(8, 25, 8));
        f.Process(int.MaxValue);
        Assert.Equal(14, f.BlockLight(new Int3(8, 25, 8)));

        w.Material = (x, y, z) => SealedCave(x, y, z, 15, -1, -1);
        f.OnCellChanged(new Int3(8, 25, 8));
        f.Process(int.MaxValue);
        Assert.Equal(0, f.BlockLight(new Int3(8, 25, 8)));

        w.Material = (x, y, z) => SealedCave(x, y, z, 15, 3, 3);
        f.OnCellChanged(new Int3(3, 25, 3));
        f.Process(int.MaxValue);

        var fresh = Make(new FakeWorld((x, y, z) => SealedCave(x, y, z, 15, 3, 3)));
        Solve(fresh, (0, 0));
        Assert.Equal(14, f.BlockLight(new Int3(3, 25, 3)));
        for (int x = 0; x < 16; x++)
            for (int z = 0; z < 16; z++)
                Assert.Equal(fresh.BlockLight(new Int3(x, 25, z)), f.BlockLight(new Int3(x, 25, z)));
        Assert.True(f.OverflowCount > 0);
    }

    [Test]
    public static void RemoveOverflowNearBorderLeavesNoGhostLight()
    {
        var w = new FakeWorld((x, y, z) => SealedCave(x, y, z, 31, 14, 8));
        var f = Make(w, null, new LightSettings(16, 64));
        Solve(f, (0, 0), (1, 0));
        Assert.True(f.BlockLight(new Int3(20, 25, 8)) > 0);

        w.Material = (x, y, z) => SealedCave(x, y, z, 31, -1, -1);
        f.OnCellChanged(new Int3(14, 25, 8));
        f.Process(int.MaxValue);

        var fresh = Make(new FakeWorld((x, y, z) => SealedCave(x, y, z, 31, -1, -1)));
        Solve(fresh, (0, 0), (1, 0));
        AssertSameLight(f, fresh);
        Assert.True(f.OverflowCount > 0);
    }

    [Test]
    public static void InitialSolveTiming()
    {
        var layout = new WorldLayout(-64, 192);
        var w = new FakeWorld((x, y, z) => y < 64 ? (ushort)1 : (ushort)0);
        var f = new VoxelLightField(w, layout, FakeWorld.Props, new LightSettings());
        f.RequestColumn(0, 0);
        f.Process(int.MaxValue);
        var f2 = new VoxelLightField(w, layout, FakeWorld.Props, new LightSettings());
        var sw = Stopwatch.StartNew();
        f2.RequestColumn(0, 0);
        f2.Process(int.MaxValue);
        sw.Stop();
        Console.WriteLine("Initial solve 16x16x256 half rock: " + sw.Elapsed.TotalMilliseconds.ToString("F2") + " ms");
        Assert.Equal(15, f2.SkyLight(new Int3(4, 100, 4)));
    }
}
