using System;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Lighting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

/// <summary>Regions far from every player leave memory by themselves, and the game does not notice.</summary>
public static class IdleTests
{
    private const int StepsPerSecond = 10;

    /// <summary>A walk with the standard settings: memory follows the player instead of the way behind it.</summary>
    [Test]
    public static void ALongWalkKeepsOnlyTheSurroundingsInMemory()
    {
        const int regions = 40;
        using var test = new TestWorld { StepsPerSecond = StepsPerSecond };
        using (GameWorld world = GameWorld.Open(WithEntities(test)))
        {
            int most = 0;
            for (int region = 0; region < regions; region++)
            {
                for (int step = 0; step < 128; step++)
                {
                    var at = new Double3((region * WorldLayout.RegionCells) + step + 0.5, Flat.Top, 8.5);
                    world.Step(at);
                    if (step == 64)
                    {
                        world.Voxels.Fill(BrickIn(region), test.Blocks.Brick);
                        Entity entity = world.Hosted.Entities.Create();
                        world.Hosted.Entities.Add(entity, new PersistentId((ulong)region + 1));
                        world.Hosted.Entities.Add(entity, at);
                    }

                    most = Math.Max(most, world.Hosted.LoadedRegionCount);
                    if (world.Hosted.PendingWriteback > 0) Thread.Sleep(1); // these steps are far faster than a game, the disk is not
                }
            }

            // Sixty seconds at 10 m/s are five regions behind the player, three or fewer wide.
            Assert.True(most <= 36, most + " regions in memory");
            Assert.False(world.Hosted.IsRegionResident(default));
            Assert.True(world.Hosted.Entities.TryGetByPersistentId(regions, out _));
            Assert.False(world.Hosted.Entities.TryGetByPersistentId(1, out _), "the entity stayed without its region");
            AssertAll(world);
        }

        using GameWorld reopened = GameWorld.Open(WithEntities(test));
        AssertAll(reopened);
        Assert.Equal(0, test.Log.Lines.Count, string.Join('\n', test.Log.Lines));

        void AssertAll(GameWorld world)
        {
            for (int region = 0; region < regions; region++)
            {
                world.LoadArea(BrickIn(region).ToDouble3());
                Assert.Equal(test.Blocks.Brick, world.Voxels.Cell(BrickIn(region)).Material, "region " + region);
                Assert.True(world.Hosted.Entities.TryGetByPersistentId((ulong)region + 1, out _), "entity of region " + region);
            }
        }

        static Int3 BrickIn(int region) => new((region * WorldLayout.RegionCells) + 60, Flat.Top + 1, 12);
    }

    /// <summary>
    /// Rules on a server read light through an attached world. After random play in which the host keeps dropping regions, it
    /// is the light of the same edits in a world that never dropped any.
    /// </summary>
    [Test]
    public static void LightOfAnAttachedWorldMatchesAWorldThatDropsNothing()
    {
        const int regions = 6;
        for (int seed = 0; seed < 3; seed++)
        {
            using var test = new TestWorld { StepsPerSecond = StepsPerSecond };
            using var model = new TestWorld { StepsPerSecond = StepsPerSecond };
            var random = new Random(seed);
            RegionResidencyConfig s = RegionResidencyConfig.Standard();
            var eager = new RegionResidencyConfig(s.MaxResident, 500_000_000L, s.MaxPinNanos, 80, 0, 0, 0, 4, 1, s.HeavyBytes, 8);
            using var host = new HostedWorld(test.Options().ToHostedOptions() with { Residency = eager });
            using var stayingHost = new HostedWorld(model.Options().ToHostedOptions());
            using GameWorld world = GameWorld.Attach(host, Lamps(test), 3);
            using GameWorld staying = GameWorld.Attach(stayingHost, Lamps(model), 3);
            int unloaded = 0;
            host.RegionUnloaded += _ => unloaded++;

            var focus = new Double3(8, Flat.Top, 8);
            for (int i = 0; i < 60; i++)
            {
                // Often at a border, so that light crosses from one region into another.
                int border = random.Next(regions + 1) * WorldLayout.RegionCells;
                focus = new Double3(border + random.Next(-4, 4) + 0.5, Flat.Top, 8);
                var cell = new Int3((int)Math.Floor(focus.X) + random.Next(-6, 7), Flat.Top - random.Next(1, 4), 8 + random.Next(-6, 7));
                bool dig = random.Next(3) != 0;
                Change(host, world, cell, dig ? MaterialId.Air : test.Blocks.Brick);
                Change(stayingHost, staying, cell, dig ? MaterialId.Air : model.Blocks.Brick);
                for (int step = random.Next(1, 25); step > 0; step--) Step(host, world, focus);
            }

            Assert.True(unloaded > 10, "seed " + seed + ": only " + unloaded + " regions left memory");
            for (int border = 0; border <= regions; border++)
            {
                focus = new Double3((border * WorldLayout.RegionCells) + 0.5, Flat.Top, 8);
                Settle(host, world, focus);
                Settle(stayingHost, staying, focus);
                for (int x = -10; x <= 10; x++)
                {
                    for (int z = 0; z < 16; z++)
                    {
                        for (int y = Flat.Top - 4; y <= Flat.Top + 1; y++)
                        {
                            var at = new Int3((border * WorldLayout.RegionCells) + x, y, z);
                            Assert.Equal(staying.Voxels.Cell(at).Material, world.Voxels.Cell(at).Material, "seed " + seed + ", cell " + at);
                            Assert.Equal(LightAt(staying, at), LightAt(world, at), "seed " + seed + ", light at " + at);
                        }
                    }
                }
            }
        }

        static void Change(HostedWorld host, GameWorld world, Int3 cell, MaterialId material)
        {
            Assert.True(host.EnsureLoaded(cell));
            if (material.IsAir) world.Voxels.Excavate(cell);
            else world.Voxels.Fill(cell, material);
        }

        static void Step(HostedWorld host, GameWorld world, Double3 focus)
        {
            host.SetFocus([focus]);
            host.Tick();
            world.Columns.SetFocus([focus]);
            world.Columns.PumpVisits(20_000);
        }

        // Light keeps changing for a while after the last edit, so wait until it stays the same.
        static void Settle(HostedWorld host, GameWorld world, Double3 focus)
        {
            long start = Stopwatch.GetTimestamp();
            for (int calm = 0; calm < 20;)
            {
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 20, "the light does not get ready");
                Step(host, world, focus);
                bool ready = true;
                for (int cx = -1; cx <= 1; cx++) ready &= world.Columns.TryGetLight(focus.FloorToCell() + new Int3(cx * 16, 0, 0), out _, out _);
                calm = ready ? calm + 1 : 0;
            }
        }
    }

    private static (int Sky, int Block) LightAt(GameWorld world, Int3 cell)
    {
        Assert.True(world.Columns.TryGetLight(cell, out int sky, out int block), "no light at " + cell);
        return (sky, block);
    }

    private static LightPropsResolver Lamps(TestWorld test) => (in CellInfo cell) =>
        cell.Material.IsAir ? default : new LightProps(cell.Material == test.Blocks.Brick ? (byte)14 : (byte)0, 15);

    private static GameWorldOptions WithEntities(TestWorld test)
    {
        var codecs = new ComponentCodecRegistry();
        codecs.Register(ComponentCodec<Double3>.Blittable("at", 1, ComponentCodecFlags.Persistent));
        return test.Options() with
        {
            Codecs = codecs,
            RegionOf = static (entities, entity) =>
            {
                Int3 cell = entities.Get<Double3>(entity).FloorToCell();
                return WorldLayout.RegionOfCell(cell.X, cell.Z);
            },
        };
    }
}
