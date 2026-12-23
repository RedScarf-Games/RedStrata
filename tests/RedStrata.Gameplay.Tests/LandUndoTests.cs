using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

/// <summary><see cref="LandUndo"/>.</summary>
public static class LandUndoTests
{
    private static readonly Double3 Center = new(8, Flat.Top, 8);

    /// <summary>Brings a row of columns to a height, as one action.</summary>
    private static void Level(LandUndo undo, GameWorld world, int height, MaterialId fill, int from = 0, int to = 8, int z = 0)
    {
        undo.Begin();
        for (int x = from; x < to; x++)
        {
            Assert.True(undo.Remember(x, z));
            world.Voxels.SetSurface(x, z, Fixed.FromCells(height), fill);
        }

        undo.End();
    }

    /// <summary>Steps far away until the two regions of the tests have left memory, which waits for the storage thread.</summary>
    private static void GoAway(GameWorld world)
    {
        bool stays = true;
        for (int i = 0; i < 10_000 && stays; i++)
        {
            world.Step(new Double3(5000, Flat.Top, 8));
            if (i % 16 == 0) System.Threading.Thread.Sleep(1);
            stays = world.CanEdit(new Int3(2, 5, 0)) || world.CanEdit(new Int3(-2, 5, 0));
        }

        Assert.False(stays, "the regions stayed");
    }

    private static int HeightOf(GameWorld world, int x, int z = 0)
    {
        Assert.True(world.Voxels.TryGetSurface(x, z, out Fixed top, out _));
        return top.FloorCell;
    }

    /// <summary>The game keeps the land under a building that somebody else has put there, but not under that of the action.</summary>
    [Test]
    public static void TheGameCanKeepColumns()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Center);
        var undo = new LandUndo(world);
        var built = new HashSet<int>();
        undo.Begin();
        for (int x = 0; x < 6; x++)
        {
            Assert.True(undo.Remember(x, 0));
            world.Voxels.SetSurface(x, 0, Fixed.FromCells(14), test.Blocks.Brick);
        }

        built.Add(1);
        undo.Also(1, 0, () => built.Remove(1));
        undo.End();

        int natural = HeightOf(world, 7);
        built.Add(4);
        Assert.True(undo.Undo((x, z) => z == 0 && !built.Contains(x), out int kept));
        Assert.Equal(1, kept);
        for (int x = 0; x < 6; x++) Assert.Equal(x == 4 ? 14 : natural, HeightOf(world, x));
        Assert.False(undo.CanUndo);
    }

    [Test]
    public static void ActionsGoBackOneByOne()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Center);
        var undo = new LandUndo(world);
        Assert.False(undo.CanUndo || undo.Undo(out _));
        Assert.Throws<InvalidOperationException>(() => undo.Remember(0, 0));
        TerrainSpan[] natural = world.Voxels.ColumnSpans(2, 0);

        Level(undo, world, 14, test.Blocks.Brick);
        Level(undo, world, 7, test.Blocks.Brick, from: 4);

        // An action may be cells too. A column counts once, and one that ends as it began counts as nothing.
        undo.Begin();
        Assert.True(undo.Remember(2, 0));
        Assert.True(world.TryDig(world.Raycast(new Double3(2.5, 30, 0.5), new Double3(0, -1, 0), 50), out _));
        Assert.True(undo.Remember(2, 0) && undo.Remember(3, 0));
        Assert.True(world.TryDig(world.Raycast(new Double3(2.5, 30, 0.5), new Double3(0, -1, 0), 50), out _));
        Assert.False(undo.CanUndo || undo.Undo(out _), "the action goes on");
        undo.End();
        undo.Begin();
        Assert.True(undo.Remember(3, 0));
        undo.End();
        Assert.Equal(3, undo.Count);
        Assert.Equal(12, HeightOf(world, 2));

        Assert.True(undo.Undo(out int kept) && kept == 0);
        Assert.Equal((14, 7), (HeightOf(world, 2), HeightOf(world, 5)));
        Assert.True(undo.Undo(out kept) && kept == 0);
        Assert.Equal((14, 14), (HeightOf(world, 2), HeightOf(world, 5)));
        Assert.True(undo.Undo(out kept) && kept == 0);
        Assert.SequenceEqual(natural, world.Voxels.ColumnSpans(2, 0));
        Assert.False(undo.CanUndo);

        Level(undo, world, 14, test.Blocks.Brick);
        undo.Clear();
        Assert.False(undo.CanUndo);
        Assert.Equal(14, HeightOf(world, 2));
    }

    [Test]
    public static void LandThatSomebodyElseChangedStays()
    {
        using var test = new TestWorld();
        GameWorldOptions options = test.Options();
        MaterialId sand = test.Blocks.Set.Add("test:sand", 0, BlockSet.Cube | MaterialFlags.Layered);
        MaterialId water = test.Blocks.Set.Add("test:water", 0, MaterialFlags.Fluid);
        using GameWorld world = GameWorld.Open(options);
        world.LoadArea(Center);
        var undo = new LandUndo(world);
        undo.Begin();
        for (int x = 0; x < 4; x++)
        {
            undo.Remember(x, 0);
            world.Voxels.SetSurface(x, 0, new Fixed((8 * 256) + 100), sand);
        }

        undo.End();
        world.Voxels.SetSurface(1, 0, new Fixed((8 * 256) + 101), sand); // a different height only
        world.Voxels.SetSpan(new Int3(2, 9, 0), MaterialId.Air, water); // water runs into the hole
        world.Voxels.SetSpan(new Int3(3, 3, 0), test.Blocks.Brick, MaterialId.Air);
        Assert.True(undo.Undo(out int kept));
        Assert.Equal(2, kept);
        Assert.Equal((Flat.Top, 8, Flat.Top, 8), (HeightOf(world, 0), HeightOf(world, 1), HeightOf(world, 2), HeightOf(world, 3)));
        Assert.True(world.Voxels.Cell(new Int3(2, 9, 0)).Fluid.IsAir);
        Assert.Equal((byte)101, world.Voxels.TerrainFill(new Int3(1, 8, 0)));
    }

    /// <summary>The viewer goes away, once after the action and once while it goes on.</summary>
    [Test]
    public static void ARegionThatLeftMemoryComesBack()
    {
        foreach (bool during in new[] { false, true })
        {
            using var test = new TestWorld { StepsPerSecond = 2 };
            using GameWorld world = test.Open();
            world.LoadArea(Center);
            var undo = new LandUndo(world);
            Level(undo, world, 14, test.Blocks.Brick, from: -4, to: 4);
            if (during)
            {
                undo.Begin();
                Assert.True(undo.Remember(2, 0));
                world.Voxels.SetSurface(2, 0, Fixed.FromCells(20), test.Blocks.Brick);
            }

            GoAway(world);
            if (during)
            {
                Assert.False(undo.Remember(3, 0));
                undo.End();
                Assert.True(undo.Undo(out int left) && left == 0);
                Assert.Equal((14, 14), (HeightOf(world, 2), HeightOf(world, 3)));
            }

            Assert.True(undo.Undo(out int kept));
            Assert.Equal(0, kept);
            for (int x = -4; x < 4; x++) Assert.Equal(Flat.Top, HeightOf(world, x));
        }
    }

    [Test]
    public static void ARegionThatCannotBeReadHoldsTheActionBack()
    {
        foreach (bool damaged in new[] { false, true })
        {
            var files = new FaultyFileSystem();
            using var test = new TestWorld { StepsPerSecond = 2, Files = files };
            using GameWorld world = test.Open();
            world.LoadArea(Center);
            var undo = new LandUndo(world);
            Level(undo, world, 14, test.Blocks.Brick, from: -4, to: 4);
            GoAway(world);
            if (damaged)
            {
                File.WriteAllBytes(test.RegionFile(0, 0), [1, 2, 3]);
                Assert.True(undo.Undo(out int kept));
                Assert.Equal(4, kept);
                Assert.Equal(Flat.Top, HeightOf(world, -2));
                Assert.False(undo.CanUndo);
                continue;
            }

            files.UnreadablePart = "r.0.0.";
            Assert.False(undo.Undo(out _));
            Assert.Equal(1, undo.Count);
            Assert.True(world.CanEdit(new Int3(-2, 5, 0)));
            Assert.Equal(14, HeightOf(world, -2));
            files.UnreadablePart = null;
            bool done = false;
            for (int i = 0; i < 300 && !done; i++)
            {
                world.Step(Center);
                done = undo.Undo(out _);
            }

            Assert.True(done);
            Assert.Equal((Flat.Top, Flat.Top), (HeightOf(world, -2), HeightOf(world, 2)));
        }
    }

    /// <summary>Things of the game go back with the land, or alone, and in the opposite order.</summary>
    [Test]
    public static void ThingsOfTheGameGoBackWithTheAction()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Center);
        var undo = new LandUndo(world);
        var calls = new List<string>();
        Assert.Throws<InvalidOperationException>(() => undo.Also(0, 0, () => { }));
        undo.Begin();
        undo.Also(0, 0, () => calls.Add("first at " + HeightOf(world, 0)));
        Assert.True(undo.Remember(0, 0));
        world.Voxels.SetSurface(0, 0, Fixed.FromCells(14), test.Blocks.Brick);
        undo.Also(300, 0, () => calls.Add("second " + world.CanEdit(new Int3(300, 5, 0))));
        Assert.True(undo.End());
        undo.Begin();
        undo.Also(0, 0, () => calls.Add("road"));
        Assert.True(undo.End());
        undo.Begin();
        Assert.True(undo.End());
        Assert.Equal(2, undo.Count);

        Assert.True(undo.Undo(out int kept) && kept == 0);
        Assert.SequenceEqual(["road"], calls);
        Assert.Equal(14, HeightOf(world, 0));
        Assert.True(undo.Undo(out kept) && kept == 0);
        Assert.SequenceEqual(["road", "second True", "first at " + Flat.Top], calls);
        Assert.False(undo.Undo(out _));

        // They count for the memory, and one that fails does not come again.
        undo = new LandUndo(world, maxBytes: 1000);
        for (int i = 0; i < 20; i++)
        {
            undo.Begin();
            undo.Also(0, 0, () => { });
            Assert.True(undo.End());
        }

        Assert.Equal(7, undo.Count);
        undo.Begin();
        undo.Also(0, 0, () => throw new NotSupportedException());
        undo.End();
        Assert.Throws<NotSupportedException>(() => undo.Undo(out _));
        Assert.Equal(6, undo.Count);
        undo.Begin();
        for (int i = 0; i < 10; i++) undo.Also(0, 0, () => { });
        Assert.False(undo.End());
        Assert.False(undo.CanUndo);
    }

    [Test]
    public static void ThingsOfTheGameWaitForTheirRegion()
    {
        foreach (bool damaged in new[] { false, true })
        {
            var files = new FaultyFileSystem();
            using var test = new TestWorld { StepsPerSecond = 2, Files = files };
            using GameWorld world = test.Open();
            world.LoadArea(Center);
            var undo = new LandUndo(world);
            int calls = 0;
            undo.Begin();
            Assert.True(undo.Remember(-2, 0));
            world.Voxels.SetSurface(-2, 0, Fixed.FromCells(14), test.Blocks.Brick);
            world.Voxels.SetSurface(2, 0, Fixed.FromCells(14), test.Blocks.Brick); // so that its region has a file
            undo.Also(2, 0, () => calls++);
            Assert.True(undo.End());
            GoAway(world);
            if (damaged) File.WriteAllBytes(test.RegionFile(0, 0), [1, 2, 3]);
            else files.UnreadablePart = "r.0.0.";
            Assert.Equal(damaged, undo.Undo(out int kept));
            Assert.Equal((damaged ? 1 : 0, 0), (kept, calls));
            Assert.Equal(damaged ? Flat.Top : 14, HeightOf(world, -2));
            Assert.Equal(damaged ? 0 : 1, undo.Count);
        }
    }

    [Test]
    public static void MemoryIsBounded()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Center);
        var undo = new LandUndo(world, maxBytes: 8 * 250 * 3);
        for (int i = 0; i < 10; i++) Level(undo, world, 11 + i, test.Blocks.Brick);
        Assert.True(undo.Count is >= 2 and <= 4, undo.Count + " actions");
        int height = 20;
        while (undo.Undo(out int kept)) Assert.Equal((0, --height), (kept, HeightOf(world, 3)));
        Assert.True(height > 11);

        // One that is too large takes the others with it, and the next one works again.
        Level(undo, world, 30, test.Blocks.Brick);
        undo.Begin();
        for (int x = -30; x < 30; x++)
        {
            Assert.True(undo.Remember(x, 3));
            world.Voxels.SetSurface(x, 3, Fixed.FromCells(5), MaterialId.Air);
        }

        undo.Also(0, 3, () => Assert.True(false, "forgotten with its action"));
        Assert.False(undo.End());
        Assert.Equal(0, undo.Count);
        Assert.True(undo.End(), "nothing goes on");
        Level(undo, world, 12, test.Blocks.Brick);
        Assert.True(undo.Undo(out _));
        Assert.Equal((30, 5), (HeightOf(world, 3), HeightOf(world, 3, 3)));
    }
}
