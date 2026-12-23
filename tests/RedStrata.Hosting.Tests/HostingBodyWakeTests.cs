using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.Physics.Bodies;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>A sleeping body notices that the world around it changed.</summary>
public static class HostingBodyWakeTests
{
    /// <summary>Top of a pillar in the air, so that only the edits of a test hold a body.</summary>
    private static readonly Int3 Pillar = new(5, 50, 5);

    private static void InTemp(Action<string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-wake-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static HostedWorld Open(string root)
    {
        var world = new HostedWorld(FormatWorld.Options(root));
        world.SetFocus([Pillar.ToDouble3()]);
        Assert.True(world.EnsureLoaded(Pillar));
        return world;
    }

    /// <summary>Drops a box of 0.8 m on a cell and waits until it sleeps.</summary>
    private static BodyHandle Sleeper(HostedWorld world, Int3 on)
    {
        BodyHandle body = world.Physics.CreateBody(new BodyDesc
        {
            Shape = BodyShape.Box,
            HalfExtents = new Double3(0.4, 0.4, 0.4),
            Position = on.ToDouble3() + new Double3(0.5, 1.5, 0.5),
        });
        for (int i = 0; i < 400 && !world.Physics.IsSleeping(body); i++) world.Tick();
        Assert.True(world.Physics.IsSleeping(body), "precondition: the body sleeps");
        Assert.Near(on.Y + 1.4, world.Physics.GetPosition(body).Y, 0.05);
        return body;
    }

    private static void Ticks(HostedWorld world, int count)
    {
        for (int i = 0; i < count; i++) world.Tick();
    }

    [Test]
    public static void ABodyFallsWhenItsGroundIsTakenAway()
    {
        InTemp(root =>
        {
            using HostedWorld world = Open(root);
            MaterialId rock = FormatWorld.Material(world.Voxels.Materials, "fix:rock");
            Assert.True(world.Voxels.Materials.TryGetBlockState("fix:brick", out BlockStateId brick));
            (string Name, Action Put, Action Take)[] kinds =
            [
                ("terrain", () => world.Voxels.Fill(Pillar, rock), () => world.Voxels.Excavate(Pillar)),
                ("block", () => world.Voxels.SetBlock(Pillar, brick), () => world.Voxels.SetBlock(Pillar, default)),
                ("object", () => world.Voxels.AddObject(Pillar, 7), () => world.Voxels.RemoveObject(Pillar, 7)),
                ("column", () => world.Voxels.SetColumn(5, 5, [TerrainSpan.Make(40, 51, rock, default)]), () => world.Voxels.RevertColumn(5, 5)),
            ];
            foreach ((string name, Action put, Action take) in kinds)
            {
                put();
                BodyHandle body = Sleeper(world, Pillar);
                take();
                Ticks(world, 30);
                Assert.True(world.Physics.GetPosition(body).Y < Pillar.Y, name + ": the body stays in the air");
                world.Physics.DestroyBody(body);
            }
        });
    }

    [Test]
    public static void OnlyBodiesAtTheEditWake()
    {
        InTemp(root =>
        {
            using HostedWorld world = Open(root);
            MaterialId rock = FormatWorld.Material(world.Voxels.Materials, "fix:rock");
            Int3 other = Pillar + new Int3(4, 0, 0);
            world.Voxels.Fill(Pillar, rock);
            world.Voxels.Fill(other, rock);
            BodyHandle near = Sleeper(world, Pillar);
            BodyHandle far = Sleeper(world, other);
            world.Voxels.Fill(Pillar + new Int3(1, 1, 0), rock);
            world.Voxels.Fill(Pillar + new Int3(0, 10, 0), rock);
            world.Tick();
            Assert.True(world.Physics.IsSleeping(near) && world.Physics.IsSleeping(far), "edits 0.1 m away wake nobody");
            world.Voxels.Fill(Pillar - Int3.UnitY, rock);
            world.Voxels.Excavate(Pillar);
            world.Tick();
            Assert.False(world.Physics.IsSleeping(near));
            Assert.True(world.Physics.IsSleeping(far));
        });
    }

    /// <summary>The example of docs/09: every building is an entity, and its boxes follow it in and out of memory.</summary>
    [Test]
    public static void SolidsFollowSavedEntities()
    {
        InTemp(root =>
        {
            using (var world = new HostedWorld(FormatWorld.Options(root)))
            {
                world.EnsureLoaded(default);
                Entity house = world.Entities.Create();
                world.Entities.Add(house, new PersistentId(5));
                world.Entities.Add(house, new FormatWorld.Spot { X = 20, Z = 30 });
                world.SaveAll();
            }

            using var again = new HostedWorld(FormatWorld.Options(root) with { Residency = HostingEntitySaveTests.Eager(5), BlockOnWrites = true });
            var ids = new Dictionary<Entity, int>();
            QueryView buildings = again.Entities.Query().With<FormatWorld.Spot>().Build();
            again.RegionLoaded += _ =>
            {
                foreach (var row in buildings.Each<FormatWorld.Spot>())
                {
                    if (!ids.ContainsKey(row.Entity)) ids.Add(row.Entity, again.Solids.Add([Box(row.C1)], 0));
                }
            };
            again.RegionUnloaded += _ =>
            {
                foreach ((Entity building, int id) in ids)
                {
                    if (!again.Entities.IsAlive(building) && ids.Remove(building)) again.Solids.Remove(id);
                }
            };
            for (int i = 0; i < 2; i++)
            {
                again.SetFocus([new Double3(20, 5, 30)]);
                Assert.True(again.EnsureLoaded(default));
                Assert.Equal(1, again.Solids.Count);
                Assert.Equal(1, again.Solids.Overlap(Aabb.Cell(new Int3(21, 1, 31)), default));
                again.SetFocus([new Double3(5000, 5, 5000)]);
                for (int t = 0; t < 400 && again.IsRegionResident(default); t++) again.Tick();
                Assert.Equal(0, again.Solids.Count);
            }

            static Aabb Box(FormatWorld.Spot spot) => new(new Double3(spot.X, 0, spot.Z), new Double3(spot.X + 5, 3, spot.Z + 5));
        });
    }

    /// <summary>Objects hold bodies like land and go with their region.</summary>
    [Test]
    public static void SolidsHoldBodiesAndGoWithTheirRegion()
    {
        InTemp(root =>
        {
            RegionPos home = WorldLayout.RegionOfCell(Pillar.X, Pillar.Z);
            using var world = new HostedWorld(FormatWorld.Options(root) with { Residency = HostingEntitySaveTests.Eager(5), BlockOnWrites = true });
            Aabb[] table = [new Aabb(new Double3(4, 50, 4), new Double3(7, 51, 7))];
            var ids = new Dictionary<RegionPos, int>();
            world.RegionLoaded += region =>
            {
                if (region == home) ids.Add(region, world.Solids.Add(table, 1));
            };
            world.RegionUnloaded += region =>
            {
                if (ids.Remove(region, out int id)) world.Solids.Remove(id);
            };
            world.SetFocus([Pillar.ToDouble3()]);
            Assert.True(world.EnsureLoaded(Pillar));
            Assert.Equal(1, world.Solids.Count);
            Assert.True(world.Collision.IsSolid(Pillar) && !world.Collision.IsSolid(Pillar + Int3.UnitY));
            BodyHandle body = Sleeper(world, Pillar);
            Double3 at = world.Physics.GetPosition(body);

            world.SetFocus([new Double3(5000, 5, 5000)]);
            for (int i = 0; i < 400 && world.IsRegionResident(home); i++) world.Tick();
            Assert.Equal(0, world.Solids.Count);
            Ticks(world, 30);
            Assert.Equal(at, world.Physics.GetPosition(body), "it sleeps on where the object will be again");

            world.SetFocus([Pillar.ToDouble3()]);
            Assert.True(world.EnsureLoaded(Pillar));
            Ticks(world, 30);
            Assert.Near(at.Y, world.Physics.GetPosition(body).Y, 0.05);

            Assert.True(world.Solids.Remove(ids[home]));
            Ticks(world, 30);
            Assert.True(world.Physics.GetPosition(body).Y < Pillar.Y, "removed by the game");
        });
    }

    /// <summary>The body slept through the unloading in place, and the land that comes back is what it lies on or not.</summary>
    [Test]
    public static void ARegionThatComesBackWakesTheBodiesInIt()
    {
        InTemp(root =>
        {
            RegionPos home = WorldLayout.RegionOfCell(Pillar.X, Pillar.Z);
            using var world = new HostedWorld(FormatWorld.Options(root) with { Residency = HostingEntitySaveTests.Eager(5), BlockOnWrites = true });
            MaterialId rock = FormatWorld.Material(world.Voxels.Materials, "fix:rock");
            world.SetFocus([Pillar.ToDouble3()]);
            Assert.True(world.EnsureLoaded(Pillar));
            world.Voxels.Fill(Pillar, rock);
            BodyHandle body = Sleeper(world, Pillar);
            Double3 at = world.Physics.GetPosition(body);
            world.SetFocus([new Double3(5000, 5, 5000)]);
            for (int i = 0; i < 400 && world.IsRegionResident(home); i++) world.Tick();
            Assert.False(world.IsRegionResident(home), "precondition: the region left");
            Ticks(world, 30);
            Assert.True(world.Physics.IsSleeping(body));
            Assert.Equal(at, world.Physics.GetPosition(body));

            Assert.True(world.EnsureLoaded(Pillar));
            world.Tick();
            Assert.False(world.Physics.IsSleeping(body), "the stored land is new to the body");
            Ticks(world, 60);
            Assert.Near(at.Y, world.Physics.GetPosition(body).Y, 0.05);

            // An edit that waits for its region comes with it.
            Assert.True(world.Physics.IsSleeping(body));
            for (int i = 0; i < 400 && world.IsRegionResident(home); i++) world.Tick();
            Assert.False(world.IsRegionResident(home), "precondition: the region left again");
            world.Voxels.Excavate(Pillar);
            Assert.True(world.EnsureLoaded(Pillar));
            Ticks(world, 30);
            Assert.True(world.Physics.GetPosition(body).Y < Pillar.Y);
        });
    }
}
