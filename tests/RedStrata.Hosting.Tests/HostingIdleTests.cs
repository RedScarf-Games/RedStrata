using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Physics.Bodies;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;

namespace RedStrata.Hosting.Tests;

/// <summary>Regions that nobody uses leave memory after the configured idle time, and only those.</summary>
public static class HostingIdleTests
{
    private const long Second = 1_000_000_000L;
    private const int StandardIdleSeconds = 60;
    private static readonly Double3 FarAway = new(5000, 5, 5000);
    private static readonly Int3 Cell = new(10, 5, 10);
    private static readonly RegionPos Region = new(0, 0);

    /// <summary>The idle time is real time at every tick rate, not a number of ticks.</summary>
    [Test]
    public static void ARegionNobodyIsNearLeavesMemoryAfterTheIdleTime()
    {
        foreach (int rate in new[] { 7, 20, 60 })
        {
            WithRoot(options =>
            {
                using var world = new HostedWorld(options with { Simulation = options.Simulation with { TickRate = rate } });
                world.SetFocus([Cell.ToDouble3()]);
                Ticks(world, 20);
                world.Voxels.SetBlock(Cell, new BlockStateId(1));
                world.SaveAll();
                world.SetFocus([FarAway]);
                Ticks(world, 20);
                var regions = new List<RegionPos>();
                Assert.Equal(1, world.CopyResidentRegions(regions));

                Ticks(world, (StandardIdleSeconds - 5) * rate);
                Assert.True(world.IsRegionResident(Region), "left too early at " + rate + " ticks per second");
                Ticks(world, 10 * rate);
                Assert.False(world.IsRegionResident(Region), "still in memory at " + rate + " ticks per second");
                Assert.Equal(0, world.CopyResidentRegions(regions));
                Assert.Equal(0, world.Voxels.ChunkCount);
                Assert.True(world.EnsureLoaded(Cell));
                Assert.Equal(1, (int)world.Voxels.Cell(Cell).Block.Value);
            });
        }
    }

    /// <summary>Synchronous loads and saves take no simulated time, so they make nothing idle. Neither does a paused game.</summary>
    [Test]
    public static void OnlyTicksMakeARegionOlder()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options with { Residency = Eager(5) });
            world.SetFocus([FarAway]);
            world.EnsureLoaded(Cell);
            for (int i = 2; i < 200; i++) world.EnsureRegionLoaded(new RegionPos(i, 0));
            for (int i = 0; i < 20; i++) world.SaveAll();
            Assert.True(world.IsRegionResident(Region));
            Assert.Equal(199 + 4, world.LoadedRegionCount, "the loaded ones and those around the viewer");
            Ticks(world, 60);
            Assert.False(world.IsRegionResident(Region));
            Assert.True(world.LoadedRegionCount <= 4, world.LoadedRegionCount + " regions stayed");
        });
    }

    /// <summary>While the world stands, no time passes in it, but regions come and go and a save ends.</summary>
    [Test]
    public static void AStandingWorldStillLoadsSavesAndUnloads()
    {
        WithRoot(options =>
        {
            using (var first = new HostedWorld(options))
            {
                Assert.True(first.EnsureLoaded(Cell));
                first.Voxels.SetBlock(Cell, new BlockStateId(1));
                first.SaveAll();
            }

            using var world = new HostedWorld(options with { Residency = Eager(5), BlockOnWrites = false });
            Ticks(world, 3);
            ulong tick = world.Simulation.Clock.TickNumber;
            world.SetFocus([Cell.ToDouble3()]);
            for (int i = 0; i < 20; i++) world.TickPaused();
            Assert.True(world.IsRegionResident(Region), "does not load");
            Assert.Equal(1, (int)world.Voxels.Cell(Cell).Block.Value);
            var active = new List<RegionPos>();
            world.CopyActiveRegions(active);
            Assert.True(active.Contains(Region), "does not wake up");

            world.Voxels.SetBlock(Cell, default);
            world.BeginSave();
            for (int i = 0; i < 5000 && world.IsSaving; i++)
            {
                world.TickPaused();
                System.Threading.Thread.Sleep(1);
            }

            Assert.False(world.IsSaving, "the save does not end");
            Assert.Equal(0, world.UnsavedRegionCount);
            world.SetFocus([FarAway]);
            for (int i = 0; i < 200; i++) world.TickPaused();
            Assert.False(world.IsRegionResident(Region), "stays in memory");
            Assert.Equal(tick, world.Simulation.Clock.TickNumber);
            world.Tick();
            Assert.Equal(tick + 1, world.Simulation.Clock.TickNumber);
        });
    }

    /// <summary>A region that is asked for in every tick stays, however long that lasts.</summary>
    [Test]
    public static void ARegionInConstantUseNeverLeaves()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options);
            world.SetFocus([FarAway]);
            for (int i = 0; i < 20 * 200; i++)
            {
                Assert.True(world.EnsureLoaded(Cell), "tick " + i);
                world.Tick();
                Assert.True(world.IsRegionResident(Region), "tick " + i);
            }
        });
    }

    /// <summary>Regions that simulate around a viewer stay although they lie outside the interest square.</summary>
    [Test]
    public static void ActiveRegionsAreNotIdle()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options with { Residency = Eager(5) });
            world.SetFocus([Cell.ToDouble3()]);
            for (int x = -4; x <= 4; x++) world.EnsureRegionLoaded(new RegionPos(x, 0));
            Ticks(world, 100);
            for (int x = -4; x <= 4; x++)
            {
                Assert.Equal(Math.Abs(x) <= 2, world.IsRegionResident(new RegionPos(x, 0)), "region " + x);
            }
        });
    }

    /// <summary>A body must not fall through the edits of a region that leaves under it.</summary>
    [Test]
    public static void AMovingBodyKeepsTheRegionsItTouches()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options with { Residency = Eager(5) });
            world.SetFocus([FarAway]);
            var side = new RegionPos(-1, 0);
            world.EnsureRegionLoaded(Region);
            world.EnsureRegionLoaded(side);
            BodyHandle body = world.Physics.CreateBody(new BodyDesc
            {
                Shape = BodyShape.Sphere,
                Position = new Double3(3, 90, 10),
            });
            world.Physics.Gravity = default;
            for (int i = 0; i < 100; i++)
            {
                world.Physics.SetVelocity(body, new Double3(0, 1, 0));
                world.Tick();
            }

            Assert.True(world.IsRegionResident(Region) && world.IsRegionResident(side));
            world.Physics.SetVelocity(body, default);
            Ticks(world, 200);
            Assert.True(world.Physics.IsSleeping(body), "precondition: the body sleeps");
            Assert.False(world.IsRegionResident(Region) || world.IsRegionResident(side));
        });
    }

    /// <summary>Walking back and forth over a border and between places loads each region once.</summary>
    [Test]
    public static void WalkingOverABorderLoadsNothingTwice()
    {
        WithRoot(options =>
        {
            using (var world = new HostedWorld(options))
            {
                for (int x = -8; x < 8; x++) world.SetBlock(new Int3(x * WorldLayout.RegionCells, 5, 0), new BlockStateId(1));
            }

            using (var world = new HostedWorld(options))
            {
                int unloaded = 0;
                int most = 0;
                world.RegionUnloaded += _ => unloaded++;
                for (int i = 0; i < 20 * 300; i++)
                {
                    double x = WorldLayout.RegionCells + (Math.Abs((i % 400) - 200) - 100) * 0.4; // 40 m to each side at 8 m/s
                    world.SetFocus([new Double3(x, 5, WorldLayout.RegionCells)]);
                    world.Tick();
                    most = Math.Max(most, world.LoadedRegionCount);
                }

                Assert.Equal(0, unloaded);
                Assert.True(most <= 16, most + " regions");
            }
        });
    }

    /// <summary>A large crowd of idle regions leaves in steps, so no single tick writes everything.</summary>
    [Test]
    public static void ManyIdleRegionsLeaveOverManyTicks()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options with { Residency = Eager(5) });
            world.SetFocus([FarAway]);
            Edit(world, 60);
            int before = world.LoadedRegionCount;
            int ticks = 0;
            while (world.UnsavedRegionCount > 0)
            {
                Assert.True(++ticks < 200, "the regions do not leave");
                world.Tick();
                int left = before - world.LoadedRegionCount;
                Assert.True(left <= 2, left + " regions left in one tick");
                before = world.LoadedRegionCount;
            }

            Assert.True(ticks >= 60 / 2);
            AssertEdits(world, 60);
        });
    }

    /// <summary>Nothing leaves memory unwritten, a broken disk is not hammered, and all goes on when it works again.</summary>
    [Test]
    public static void RegionsStayWhileTheDiskRefusesThem()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.", failWrites: int.MaxValue);
            using (var world = new HostedWorld(options with { FileSystem = files, Residency = Eager(5) }))
            {
                world.SetFocus([FarAway]);
                Edit(world, 30);
                Ticks(world, 1000);
                Assert.Equal(30, world.UnsavedRegionCount);
                for (int i = 0; i < 30; i++) Assert.True(world.IsRegionResident(new RegionPos(i, 0)), "region " + i);
                Assert.True(files.FailedWrites is > 0 and < 30, files.FailedWrites + " attempts in 1000 ticks");

                files.FailWrites(0);
                Ticks(world, 200);
                Assert.Equal(0, world.UnsavedRegionCount);
                Assert.True(world.LoadedRegionCount <= 4);
                AssertEdits(world, 30);
            }

            using var reopened = new HostedWorld(options);
            AssertEdits(reopened, 30);
        });
    }

    /// <summary>One file that cannot be written holds back neither the others nor the tick.</summary>
    [Test]
    public static void OneRefusedFileDoesNotHoldTheOthersInMemory()
    {
        foreach (int refused in new[] { 0, 7, 29 })
        {
            WithRoot(options =>
            {
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "r." + refused + ".0.", failWrites: int.MaxValue);
                using var world = new HostedWorld(options with { FileSystem = files, Residency = Eager(5) });
                world.SetFocus([FarAway]);
                Edit(world, 30);
                Ticks(world, 1000);
                Assert.Equal(1, world.UnsavedRegionCount);
                Assert.True(world.IsRegionResident(new RegionPos(refused, 0)));
                files.FailWrites(0);
                Ticks(world, 200);
                Assert.Equal(0, world.UnsavedRegionCount);
                AssertEdits(world, 30);
            });
        }
    }

    /// <summary>
    /// A load on demand also brings in what the viewers need. Edits made there before must show at once, and must not come
    /// back over a later edit.
    /// </summary>
    [Test]
    public static void EditsOfARegionLoadedOnTheSideAreReplayedAtOnce()
    {
        WithRoot(options =>
        {
            using (var world = new HostedWorld(options)) Edit(world, 1);
            using (var world = new HostedWorld(options))
            {
                Int3 early = Cell + new Int3(1, 0, 0);
                world.Voxels.SetBlock(early, new BlockStateId(1));
                world.SetFocus([Cell.ToDouble3()]);
                Assert.True(world.EnsureLoaded(new Int3(5000, 5, 0)));
                Assert.True(world.IsRegionResident(Region), "precondition: loaded on the side");
                Assert.Equal(1, (int)world.Voxels.Cell(early).Block.Value);
                world.Voxels.SetBlock(early, default);
                world.Tick();
                Assert.True(world.Voxels.Cell(early).Block.IsNone, "an old edit came back");
                Assert.Equal(1, (int)world.Voxels.Cell(Cell).Block.Value);
            }
        });
    }

    /// <summary>
    /// A save that has to load a region starts to load those around the viewers and to unload idle ones. It counts none of
    /// them as unsaved.
    /// </summary>
    [Test]
    public static void ASaveCoversRegionsThatComeAndGo()
    {
        const int regions = 30;
        for (int ticks = 0; ticks < 8; ticks++)
        {
            WithRoot(options =>
            {
                var elsewhere = new RegionPos(-20, 0);
                options = options with { RegionOf = (_, _) => elsewhere };
                using (var world = new HostedWorld(options)) Edit(world, regions);
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.");
                using (var world = new HostedWorld(options with { FileSystem = files, Residency = Eager(5) }))
                {
                    world.SetFocus([FarAway]);
                    for (int i = 0; i < regions / 2; i++) world.SetBlock(EditIn(i) + new Int3(1, 0, 0), new BlockStateId(1));
                    Ticks(world, ticks);
                    world.Entities.Add(world.Entities.Create(), new PersistentId(1));
                    var viewers = new Double3[regions / 2];
                    for (int i = 0; i < viewers.Length; i++) viewers[i] = EditIn((regions / 2) + i).ToDouble3();
                    world.SetFocus(viewers);
                    world.SaveAll();
                    Assert.Equal(0, world.UnsavedRegionCount, "after " + ticks + " ticks");
                    files.FailWrites(int.MaxValue); // so that closing the world cannot repair it
                }

                using var reopened = new HostedWorld(options);
                AssertEdits(reopened, regions);
                for (int i = 0; i < regions / 2; i++)
                {
                    Assert.Equal(1, (int)reopened.Voxels.Cell(EditIn(i) + new Int3(1, 0, 0)).Block.Value, "region " + i);
                }
            });
        }
    }

    [Test]
    public static void ResidencyForWidensTheStandardSquare()
    {
        RegionResidencyConfig standard = RegionResidencyConfig.Standard();
        Assert.Equal(standard.HalfExtent, HostedWorldOptions.ResidencyFor(100).HalfExtent);
        RegionResidencyConfig wide = HostedWorldOptions.ResidencyFor(500);
        Assert.Equal(500.0, wide.HalfExtent + wide.Margin);
        Assert.Equal(standard.IdleNanos, wide.IdleNanos);
        Assert.Equal(StandardIdleSeconds * Second, wide.IdleNanos);
    }

    private static RegionResidencyConfig Eager(int idleTicks) => HostingEntitySaveTests.Eager(idleTicks);

    /// <summary>One edited block in each of the first regions along X.</summary>
    private static void Edit(HostedWorld world, int regions)
    {
        for (int i = 0; i < regions; i++) world.SetBlock(EditIn(i), new BlockStateId(1));
        Assert.Equal(regions, world.UnsavedRegionCount);
    }

    private static void AssertEdits(HostedWorld world, int regions)
    {
        for (int i = 0; i < regions; i++)
        {
            Assert.True(world.EnsureLoaded(EditIn(i)));
            Assert.Equal(1, (int)world.Voxels.Cell(EditIn(i)).Block.Value, "region " + i);
        }
    }

    private static Int3 EditIn(int region) => new(region * WorldLayout.RegionCells + 10, 5, 10);

    private static void Ticks(HostedWorld world, int count)
    {
        for (int i = 0; i < count; i++) world.Tick();
    }

    private static void WithRoot(Action<HostedWorldOptions> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-idle-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(HostingPersistenceTests.OptionsForRoot(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
