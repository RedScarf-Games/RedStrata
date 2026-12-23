using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Hosting.Tests;

/// <summary><see cref="EntitySolids{T}"/>.</summary>
public static class EntitySolidsTests
{
    private static void Boxes(Entity entity, in FormatWorld.Spot spot, List<Aabb> into)
    {
        if (spot.X < 0) return;
        into.Add(new Aabb(new Double3(spot.X, 0, spot.Z), new Double3(spot.X + 5, 3, spot.Z + 5)));
        into.Add(new Aabb(new Double3(spot.X, 3, spot.Z), new Double3(spot.X + 1, 5, spot.Z + 1)));
    }

    private static Entity House(HostedWorld world, ulong id, int x, int z)
    {
        Entity house = world.Entities.Create();
        world.Entities.Add(house, new PersistentId(id));
        world.Entities.Add(house, new FormatWorld.Spot { X = x, Z = z });
        return house;
    }

    private static bool At(HostedWorld world, int x, int z) => world.Solids.Overlap(Aabb.Cell(new Int3(x, 1, z)), default) == 1;

    [Test]
    public static void SolidsFollowEntitiesAndRegions()
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-solids-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var world = new HostedWorld(FormatWorld.Options(root) with { Residency = HostingEntitySaveTests.Eager(5), BlockOnWrites = true }))
            {
                world.EnsureLoaded(default);
                Entity early = House(world, 1, 50, 50);
                var solids = new EntitySolids<FormatWorld.Spot>(world, Boxes);
                Assert.True(At(world, 51, 51), "it was there before");
                Entity house = House(world, 5, 20, 30);
                Assert.False(At(world, 21, 31));
                solids.Update(house);
                Assert.True(At(world, 21, 31));
                var ids = new int[1];
                Assert.Equal(1, world.Solids.Overlap(Aabb.Cell(new Int3(21, 1, 31)), ids));
                Assert.True(solids.TryGetEntity(ids[0], out Entity found) && found == house);
                Assert.True(world.Solids.TryGet(ids[0], out long tag, out _) && tag == 5);
                int other = world.Solids.Add([Aabb.Cell(new Int3(90, 1, 90))], 0);
                Assert.False(solids.TryGetEntity(other, out _));

                world.Entities.Set(house, new FormatWorld.Spot { X = 25, Z = 30 });
                solids.Update(house);
                solids.Update(house);
                Assert.True(!At(world, 21, 31) && At(world, 29, 31), "moved");
                Assert.False(solids.TryGetEntity(ids[0], out _));
                Assert.Equal(3, world.Solids.Count);

                world.Entities.Set(house, new FormatWorld.Spot { X = int.MaxValue, Z = 30 });
                Assert.Throws<ArgumentException>(() => solids.Update(house));
                Assert.True(At(world, 29, 31), "the old one stays");
                world.Entities.Set(house, new FormatWorld.Spot { X = 25, Z = 30 });

                world.Entities.Destroy(early);
                solids.Update(early);
                Assert.Equal(2, world.Solids.Count);
                Entity flat = House(world, 6, -5, 3);
                solids.Update(flat);
                Assert.Equal(2, world.Solids.Count, "no box");

                int seen = -1;
                world.RegionLoaded += pos =>
                {
                    if (pos == default) seen = world.Solids.Count;
                };
                for (int i = 0; i < 2; i++)
                {
                    world.SetFocus([new Double3(5000, 5, 5000)]);
                    for (int t = 0; t < 400 && world.IsRegionResident(default); t++) world.Tick();
                    Assert.Equal(1, world.Solids.Count, "only the one that is no entity");
                    world.SetFocus([new Double3(20, 5, 30)]);
                    Assert.True(world.EnsureLoaded(default));
                    Assert.True(seen == 2 && At(world, 29, 31), "there before the handler of the game");
                    seen = -1;
                }
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
