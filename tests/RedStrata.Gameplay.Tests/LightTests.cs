using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Lighting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

public static class LightTests
{
    private static readonly Double3 Center = new(8.5, Flat.Top, 8.5);
    private static readonly Int3 Above = new(8, Flat.Top, 8);
    private static readonly Int3 Below = new(8, 0, 8);

    [Test]
    public static void HeadlessWorldIsLitAndAShaftGetsSkyLight()
    {
        using var test = new TestWorld();
        using GameWorld world = OpenLit(test);
        world.LoadArea(Center);
        Assert.False(world.Columns.TryGetLight(Above, out _, out _), "nothing is solved before the first step");

        // LoadArea has set the focus, so a view can go on before the first step.
        Until(() => Lit(world, Center), () => world.Columns.PumpVisits(20_000));
        Assert.Equal((15, 0), Light(world, Above));
        Assert.Equal((0, 0), Light(world, Below));

        for (int y = Flat.Top - 1; y >= Below.Y; y--) world.Voxels.Excavate(At(Below, y));
        StepUntil(world, Center, () => Light(world, Below) == (15, 0));

        world.Voxels.Fill(Below, test.Blocks.Brick);
        StepUntil(world, Center, () => Light(world, At(Below, 1)) == (15, 13));
    }

    [Test]
    public static void LightIsOffUntilSomebodyTurnsItOn()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Center);
        for (int i = 0; i < 10; i++) world.Step(Center);
        Assert.Null(world.Columns.Light);
        Assert.False(world.Columns.TryGetLight(Above, out _, out _));
        Assert.True(ReferenceEquals(world.Voxels, world.Columns.Voxels) && ReferenceEquals(world.Jobs, world.Columns.Jobs));

        // As a view does it.
        world.Columns.EnableLight(MaterialLight.FromFlags(world.Voxels.Materials));
        StepUntil(world, Center, () => world.Columns.TryGetLight(Above, out _, out _));
        Assert.Throws<InvalidOperationException>(() => world.Columns.EnableLight(MaterialLight.FromFlags(world.Voxels.Materials)));
    }

    [Test]
    public static void RadiusIsGivenOnceAndCanChangeAtRunTime()
    {
        using var test = new TestWorld();
        using GameWorld world = GameWorld.Open(test.Options() with { ViewRadius = 4, Light = Lamps(test) });
        Assert.Equal((4, 4), (world.Columns.MaxRadius, world.Columns.Radius));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.Columns.Radius = 5);
        world.Columns.Radius = 2;
        world.LoadArea(Center);
        StepUntil(world, Center, () => AllReady(world, 2));
        Assert.False(world.Columns.IsReady(4, 4));
        world.Columns.Radius = 4;
        StepUntil(world, Center, () => AllReady(world, 4));
    }

    /// <summary>The terrain cache that a world makes is large enough for its own radius.</summary>
    [Test]
    public static void EveryViewRadiusOpens()
    {
        foreach (int radius in new[] { GameWorldOptions.MinViewRadius, GameWorldOptions.MaxViewRadius })
        {
            using var test = new TestWorld();
            using GameWorld world = GameWorld.Open(test.Options() with { ViewRadius = radius, Light = Lamps(test) });
            Assert.Equal(radius, world.Columns.MaxRadius);
        }
    }

    /// <summary>Two players far apart both have light; one who leaves takes nothing from the other.</summary>
    [Test]
    public static void EveryFocusIsLit()
    {
        using var test = new TestWorld();
        using GameWorld world = OpenLit(test);
        var far = new Double3(1000.5, Flat.Top, 8.5);
        Double3[] both = [Center, far];
        StepUntil(world, both, () => Lit(world, Center) && Lit(world, far));
        StepUntil(world, [far], () => !Lit(world, Center));
        Assert.True(Lit(world, far));
        StepUntil(world, both, () => Lit(world, Center) && Lit(world, far));
    }

    [Test]
    public static void ListOfChangedSectionsDoesNotGrowWithoutAView()
    {
        using var test = new TestWorld();
        using GameWorld world = OpenLit(test);
        var changed = new List<Int3>();
        for (int i = 0; i < 10; i++)
        {
            Double3 at = Center + new Double3(i * 16, 0, 0);
            StepUntil(world, at, () => Lit(world, at));
            world.Columns.Light!.DrainDirtySections(changed);
            Assert.Equal(0, changed.Count);
        }
    }

    /// <summary>
    /// An attached world is lit by one system of the game. Regions go out of memory there while the light around them stays, so
    /// it must be forgotten: their edits are not in the cells until they are loaded again.
    /// </summary>
    [Test]
    public static void AttachedWorldForgetsTheLightOfARegionThatLeftMemory()
    {
        using var test = new TestWorld();
        LightPropsResolver lamps = Lamps(test);
        RegionResidencyConfig s = RegionResidencyConfig.Standard();
        using var host = new HostedWorld(test.Options().ToHostedOptions() with
        {
            Residency = new RegionResidencyConfig(s.MaxResident, 100_000_000L, s.MaxPinNanos, 16, 0, 0, 0, 4, 1, s.HeavyBytes, 8),
        });
        using GameWorld world = GameWorld.Attach(host, lamps, 3);
        Assert.Null(world.Columns.Jobs);
        Assert.Equal(3, world.Columns.MaxRadius);

        var lamp = new Int3(8, 4, 8);
        host.EnsureLoaded(lamp);
        world.Voxels.Excavate(At(lamp, 5));
        world.Voxels.Fill(lamp, test.Blocks.Brick);
        Tick(Center, () => Lit(world, Center));
        Assert.Equal((0, 13), Light(world, At(lamp, 5)));

        // The host drops the region, but the light keeps its place.
        Tick(new Double3(5000, Flat.Top, 5000), () => !world.IsColumnLoaded(0, 0));
        Assert.False(world.Columns.TryGetLight(At(lamp, 5), out _, out _));
        Assert.False(world.Columns.IsReady(0, 0));

        Tick(Center, () => Lit(world, Center));
        Assert.Equal((0, 13), Light(world, At(lamp, 5)));

        void Tick(Double3 focus, Func<bool> done)
        {
            // Regions come from a background thread, so the limit is a time and not a number of ticks.
            var clock = Stopwatch.StartNew();
            while (!done() && clock.ElapsedMilliseconds < 20_000)
            {
                host.SetFocus([focus]);
                host.Tick();
                world.Columns.SetFocus([Center]);
                world.Columns.PumpVisits(20_000);
            }

            Assert.True(done());
        }
    }

    [Test]
    public static void DisposeReleasesTheLightAndLeavesTheHostAlone()
    {
        using var test = new TestWorld();
        LightPropsResolver lamps = Lamps(test);
        using var host = new HostedWorld(test.Options().ToHostedOptions());
        Assert.Throws<ArgumentOutOfRangeException>(() => GameWorld.Attach(host, lamps, 33));
        GameWorld world = GameWorld.Attach(host, lamps);
        Assert.Equal(4, world.Columns.MaxRadius);
        world.Dispose();
        world.Dispose();
        Assert.Throws<ObjectDisposedException>(() => world.Columns.PumpVisits(1));
        host.SetFocus([Center]);
        host.Tick();

        GameWorld own = OpenOther(lamps);
        ColumnStreamer columns = own.Columns;
        own.Dispose();
        Assert.Throws<ObjectDisposedException>(() => columns.PumpVisits(1));

        static GameWorld OpenOther(LightPropsResolver light)
        {
            using var other = new TestWorld();
            GameWorld world = GameWorld.Open(other.Options() with { Light = light });
            world.Step(Center);
            world.Dispose();
            return world;
        }
    }

    /// <summary>Stone blocks light, brick shines with 14.</summary>
    private static LightPropsResolver Lamps(TestWorld test) => (in CellInfo cell) =>
        cell.Material.IsAir ? default : new LightProps(cell.Material == test.Blocks.Brick ? (byte)14 : (byte)0, 15);

    private static Int3 At(Int3 cell, int y) => new(cell.X, y, cell.Z);

    private static GameWorld OpenLit(TestWorld test) => GameWorld.Open(test.Options() with { Light = Lamps(test) });

    private static (int Sky, int Block) Light(GameWorld world, Int3 cell)
    {
        Assert.True(world.Columns.TryGetLight(cell, out int sky, out int block), "no light at " + cell);
        return (sky, block);
    }

    private static bool Lit(GameWorld world, Double3 at) =>
        world.Columns.TryGetLight(at.FloorToCell(), out int sky, out _) && sky == 15;

    private static bool AllReady(GameWorld world, int radius)
    {
        for (int z = -radius; z <= radius; z++)
        {
            for (int x = -radius; x <= radius; x++)
            {
                if (!world.Columns.IsReady(x, z)) return false;
            }
        }

        return true;
    }

    private static void StepUntil(GameWorld world, Double3 focus, Func<bool> done) => StepUntil(world, [focus], done);

    private static void StepUntil(GameWorld world, Double3[] focuses, Func<bool> done) => Until(done, () => world.Step(focuses));

    /// <summary>Repeats until the terrain workers and the light are far enough.</summary>
    private static void Until(Func<bool> done, Action step)
    {
        long start = Stopwatch.GetTimestamp();
        while (!done())
        {
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 20, "the light does not get ready");
            step();
            Thread.Sleep(1);
        }
    }
}
