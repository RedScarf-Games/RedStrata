using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Physics.Bodies;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Serialization;

namespace RedStrata.Hosting.Tests;

/// <summary><see cref="HostedWorldOptions.FluidRule"/>, mostly with <see cref="VolumeWater"/>.</summary>
public static class HostingFluidRuleTests
{
    private static readonly Double3 Here = new(0, 5, 0);
    private static readonly Double3 Away = new(5000, 5, 5000);

    private static void InTemp(Action<string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-rule-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static HostedWorldOptions With(string root, VolumeWater water) =>
        FormatWorld.Options(root) with { FluidRule = water.Start, RegionData = [water], FluidBudget = 1 << 16 };

    private static MaterialId Rock(HostedWorld world) => FormatWorld.Material(world.Voxels.Materials, "fix:rock");

    /// <summary>Digs, fills and pours around the corner of four regions, so that water crosses their borders all the time.</summary>
    private static long Work(HostedWorld world, VolumeWater water, int from, int ticks, long total)
    {
        MaterialId rock = Rock(world);
        for (int tick = from; tick < from + ticks; tick++)
        {
            ulong roll = Hash64.Mix(9, tick);
            int x = (int)(roll % 24) - 12, z = (int)((roll >> 8) % 24) - 12, y = (int)((roll >> 16) % 8) - 6;
            switch ((roll >> 24) % 4)
            {
                case 0: world.Voxels.Fill(new Int3(x, y, z), rock); break;
                case 1:
                    water.Pour(x, z, 700);
                    total += 700;
                    break;
                default: world.Voxels.Excavate(new Int3(x, y, z)); break;
            }

            world.Tick();
            Assert.Equal(total, water.Total, "after tick " + tick);
        }

        return total;
    }

    /// <summary>The levels must be what the volumes give, also after they came back from a file.</summary>
    private static void CheckLevels(HostedWorld world, VolumeWater water)
    {
        for (int x = -40; x < 40; x++)
        {
            for (int z = -40; z < 40; z++)
            {
                int volume = water.VolumeAt(x, z), wet = 0;
                for (int y = -32; y < 64; y++)
                {
                    if (!water.Levels.TryGet(FluidCells.Key(new Int3(x, y, z)), out FluidEntry entry)) continue;
                    wet++;
                    Assert.False(world.Voxels.Solid(new Int3(x, y, z)), "water in rock");
                    Assert.True(world.Fluids.Sample(new Double3(x + 0.5, y + 0.01, z + 0.5), out _));
                    Assert.True(entry.Level is > 0 and <= FluidLevelMap.SourceLevel);
                }

                Assert.Equal((volume + 255) / 256, wet, "wet cells at " + x + " " + z);
            }
        }
    }

    [Test]
    public static void VolumesAreKeptThroughFlowEditsSaveAndReload()
    {
        InTemp(root =>
        {
            long total;
            var before = new int[80 * 80];
            ulong levels;
            var water = new VolumeWater();
            using (var world = new HostedWorld(With(root, water)))
            {
                Assert.True(ReferenceEquals(water, world.FluidRule));
                Assert.Throws<InvalidOperationException>(() => _ = world.FluidSimulator);
                FormatWorld.LoadAll(world);
                world.SetFocus([Here]);
                water.Pour(3, 3, 20_000);
                total = Work(world, water, 0, 300, 20_000);
                CheckLevels(world, water);
                Assert.True(water.VolumeAt(-3, -3) + water.VolumeAt(-9, -9) + water.VolumeAt(9, -9) > 0, "it crossed the region borders");
                world.SaveAll();
                for (int i = 0; i < before.Length; i++) before[i] = water.VolumeAt((i % 80) - 40, (i / 80) - 40);
                levels = water.Levels.Hash();
                Assert.True(world.Voxels.Cell(new Int3(3, 0, 3)).Fluid.IsAir, "the rule writes no voxels");
            }

            water = new VolumeWater();
            using (var world = new HostedWorld(With(root, water)))
            {
                FormatWorld.LoadAll(world);
                Assert.Equal(total, water.Total);
                Assert.Equal(0, world.UnsavedRegionCount, "loading changes nothing");
                for (int i = 0; i < before.Length; i++) Assert.Equal(before[i], water.VolumeAt((i % 80) - 40, (i / 80) - 40));
                Assert.Equal(levels, water.Levels.Hash());
                CheckLevels(world, water);
                world.SetFocus([Here]);
                Work(world, water, 300, 100, total);
                CheckLevels(world, water);
            }
        });
    }

    /// <summary>A small flow shows in no level, but it is in the region that leaves.</summary>
    [Test]
    public static void VolumesGoAndComeWithTheirRegions()
    {
        InTemp(root =>
        {
            var water = new VolumeWater();
            using var world = new HostedWorld(With(root, water) with { Residency = HostingEntitySaveTests.Eager(5), BlockOnWrites = true });
            world.SetFocus([Here]);
            FormatWorld.LoadAll(world);
            water.Pour(-1, 4, 20 * 256);
            for (int i = 0; i < 400; i++) world.Tick();
            Assert.Equal(20L * 256, water.Total);
            Assert.True(water.VolumeAt(0, 4) > 0 && water.VolumeAt(-1, 4) > 0, "precondition: water in two regions");

            for (int turn = 0; turn < 3; turn++)
            {
                world.SaveAll();
                water.Pour(-2, 4, 3); // no level changes with it on every turn, and the rule tells the host in the next tick
                world.Tick();
                long total = (20 * 256) + ((turn + 1) * 3);
                Assert.Equal(total, water.Total);

                world.SetFocus([Away]);
                for (int i = 0; i < 400 && world.IsRegionResident(new RegionPos(0, 0)) | world.IsRegionResident(new RegionPos(-1, 0)); i++) world.Tick();
                Assert.Equal((0L, 0, 0), (water.Total, water.Levels.Count, water.AwakeChunks), "nothing stays behind");
                Assert.False(world.Fluids.Sample(new Double3(-0.5, 0.01, 4.5), out _));

                // An edit that waits for its region changes the bed under the stored water.
                world.Voxels.Excavate(new Int3(-1, -1 - turn, 4));
                world.SetFocus([Here]);
                FormatWorld.LoadAll(world);
                Assert.Equal(total, water.Total);
                CheckLevels(world, water);
                for (int i = 0; i < 100; i++) world.Tick();
                Assert.Equal(total, water.Total);
                CheckLevels(world, water);
                Assert.True(water.VolumeAt(-1, 4) >= 256 * (turn + 1), "it ran into the hole");
            }
        });
    }

    [Test]
    public static void ABodyFloatsInTheVolumesAndSinksWithThem()
    {
        InTemp(root =>
        {
            var water = new VolumeWater();
            using var world = new HostedWorld(With(root, water));
            FormatWorld.LoadAll(world);
            for (int i = 0; i < 36; i++) Dig(world, 8 + (i % 6), 8 + (i / 6));
            for (int i = 0; i < 36; i++) water.Pour(8 + (i % 6), 8 + (i / 6), 5 * 256);
            world.SetFocus([Here]);
            BodyHandle body = world.Physics.CreateBody(new BodyDesc
            {
                Shape = BodyShape.Box,
                HalfExtents = new Double3(0.5, 0.5, 0.5),
                Mass = 400,
                Position = new Double3(11, 1, 11),
            });
            for (int i = 0; i < 1200; i++) world.Tick();
            double y = world.Physics.GetPosition(body).Y;
            Assert.True(y is > -1.6 and < -0.4, "it floats at " + y);

            // A drain: the same water stands lower, and the body wakes and follows it.
            for (int i = 0; i < 36; i++) Dig(world, 14 + (i % 6), 8 + (i / 6));
            for (int i = 0; i < 1200; i++) world.Tick();
            Assert.Equal(180L * 256, water.Total);
            double lower = world.Physics.GetPosition(body).Y;
            Assert.True(lower < y - 1.5, "it went down to " + lower);
        });
    }

    private static void Dig(HostedWorld world, int x, int z)
    {
        for (int y = -6; y < 0; y++) world.Voxels.Excavate(new Int3(x, y, z));
    }

    /// <summary>Writes down in which order the host calls, and passes on nothing.</summary>
    private sealed class Notes : IFluidRule
    {
        public readonly List<string> Calls = new();
        public readonly List<StoredFluid> Stored = new();
        public FluidContext? Context;
        public FluidLevelMap Levels { get; } = new();

        public void CellsEdited(Int3 bottom, int count) => Calls.Add("edit " + bottom.X + " " + count);

        public void RegionLoaded(RegionPos region, IReadOnlyList<StoredFluid> stored)
        {
            Calls.Add("load " + region.X + " " + region.Z);
            Stored.AddRange(stored);
        }

        public void RegionStarted(RegionPos region) => Calls.Add("start " + region.X + " " + region.Z);

        public void RegionUnloaded(RegionPos region) => Calls.Add("unload " + region.X + " " + region.Z);

        public void Tick(ulong tick, int budget) => Calls.Add("tick " + tick);
    }

    [Test]
    public static void TheHostCallsTheRuleInOrder()
    {
        InTemp(root =>
        {
            using (var world = new HostedWorld(FormatWorld.Options(root)))
            {
                FormatWorld.LoadAll(world);
                world.FluidSimulator.AddSource(new Int3(20, 0, 20), FormatWorld.Material(world.Voxels.Materials, "fix:water"));
                world.SaveAll();
            }

            var rule = new Notes();
            HostedWorldOptions options = FormatWorld.Options(root) with
            {
                FluidRule = c =>
                {
                    rule.Context = c;
                    return rule;
                },
                Residency = HostingEntitySaveTests.Eager(5),
                BlockOnWrites = true,
            };
            using (var world = new HostedWorld(options))
            {
                Assert.True(ReferenceEquals(world.Voxels, rule.Context!.Voxels));
                world.RegionLoaded += pos => rule.Calls.Add("game " + pos.X + " " + pos.Z);
                world.Voxels.Excavate(new Int3(5, -1, 5)); // waits
                rule.Calls.Clear();
                world.EnsureRegionLoaded(new RegionPos(0, 0));
                world.EnsureRegionLoaded(new RegionPos(1, 0)); // never saved
                // The edit comes twice: when it is made again, unless the cell is as it was, and once the rule knows the region.
                string[] calls = rule.Calls.ToArray();
                Assert.Equal("load 0 0", calls.First(c => !c.StartsWith("edit", StringComparison.Ordinal)));
                int load = Array.IndexOf(calls, "load 0 0");
                Assert.SequenceEqual(new[] { "load 0 0", "edit 5 1", "game 0 0", "load 1 0", "game 1 0" }, calls[load..]);

                Assert.Equal(1, rule.Stored.Count(s => s.Level == FluidLevelMap.SourceLevel), "the levels of the rule before it");
                rule.Calls.Clear();
                world.SetFocus([new Double3(20, 5, 20)]);
                world.Tick();
                Assert.True(rule.Calls.IndexOf("start 0 0") >= 0 && rule.Calls.IndexOf("start 0 0") < rule.Calls.IndexOf("tick 1"));

                // What changed without a level is saved when the rule says so.
                world.SaveAll();
                Assert.Equal(0, world.UnsavedRegionCount);
                rule.Context.RegionChanged(new RegionPos(0, 0));
                Assert.Equal(1, world.UnsavedRegionCount);
                world.SaveAll();
                rule.Context.LevelChanged(new Int3(200, 0, 5));
                Assert.Equal(1, world.UnsavedRegionCount);
                Assert.Throws<InvalidOperationException>(() => rule.Context.RegionChanged(new RegionPos(9, 9)));

                rule.Calls.Clear();
                world.SetFocus([Away]);
                for (int i = 0; i < 400 && world.IsRegionResident(default); i++) world.Tick();
                Assert.Equal(1, rule.Calls.Count(c => c == "unload 0 0"));
            }

            // The rule saved no levels, so the old ones are gone. The water itself is in the voxel world.
            using var again = new HostedWorld(FormatWorld.Options(root));
            FormatWorld.LoadAll(again);
            Assert.Equal(0, again.FluidSimulator.Levels.Count);
            Assert.False(again.Voxels.Cell(new Int3(20, 0, 20)).Fluid.IsAir);
        });
    }

    [Test]
    public static void AFactoryThatFailsLeavesTheWorldClosed()
    {
        InTemp(root =>
        {
            Assert.Throws<InvalidOperationException>(() => _ = new HostedWorld(FormatWorld.Options(root) with { FluidRule = _ => null! }));
            Assert.Throws<NotSupportedException>(() => _ = new HostedWorld(FormatWorld.Options(root) with { FluidRule = _ => throw new NotSupportedException() }));
            var rules = new FluidRules();
            using var world = new HostedWorld(FormatWorld.Options(root) with { FluidRule = c => new FluidSimulator(c, rules) });
            Assert.True(ReferenceEquals(world.FluidRule, world.FluidSimulator));
        });
    }
}
