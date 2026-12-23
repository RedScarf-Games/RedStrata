using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Incremental <see cref="HostedWorld.SaveAll()"/> and <see cref="SaveMode.Full"/> behaviour.</summary>
public static class HostingIncrementalSaveTests
{
    /// <summary>Region selector: the region of an entity is its Lane value.</summary>
    internal struct Lane
    {
        public int Value;
    }

    /// <summary>Persistent gameplay state used to exercise the entity-change path.</summary>
    internal struct Score
    {
        public int Value;
    }

    private static readonly Int3 CellA = new(1, 5, 1);
    private static readonly Int3 CellB = new(130, 5, 1);

    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-incsave-" + Guid.NewGuid().ToString("N"));
    }

    private static HostedWorldOptions OptionsFor(string root)
    {
        var materials = new MaterialRegistry();
        materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision));
        materials.Freeze();
        var codecs = new ComponentCodecRegistry();
        codecs.Register(ComponentCodec<PersistentId>.Blittable("pid", 1, ComponentCodecFlags.Persistent));
        codecs.Register(ComponentCodec<Lane>.Blittable("lane", 2, ComponentCodecFlags.Persistent));
        codecs.Register(ComponentCodec<Score>.Blittable("score", 3, ComponentCodecFlags.Persistent));
        codecs.Freeze();
        return new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials)
        {
            Codecs = codecs,
            RegionOf = static (EntityWorld w, Entity e) => new RegionPos(w.Get<Lane>(e).Value, 0),
        };
    }

    /// <summary>Loads the regions containing <see cref="CellA"/> and <see cref="CellB"/>.</summary>
    private static void LoadBoth(HostedWorld world)
    {
        world.SetFocus(new List<Double3>
        {
            new Double3(CellA.X, CellA.Y, CellA.Z),
            new Double3(CellB.X, CellB.Y, CellB.Z),
        });
        for (int i = 0; i < 10; i++)
        {
            world.Tick();
        }
    }

    private static void EditBoth(HostedWorld world)
    {
        world.Voxels.SetBlock(CellA, new BlockStateId(1));
        world.Voxels.SetBlock(CellB, new BlockStateId(1));
    }

    private static int CountInLane(EntityWorld w, int lane)
    {
        int n = 0;
        foreach (var row in w.Query().Read<PersistentId>().Build().Each<PersistentId>())
        {
            if (w.Get<Lane>(row.Entity).Value == lane)
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>A region with no edits and no entity change is not staged by a second save.</summary>
    [Test]
    public static void CleanRegionIsNotRestaged()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            using var world = new HostedWorld(options);
            LoadBoth(world);
            EditBoth(world);
            world.SaveAll();
            Assert.True(world.LastSaveStagedRegionCount >= 2, "first save stages the edited regions");

            world.SaveAll();
            Assert.Equal(0, world.LastSaveStagedRegionCount);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary>An entity moved from region 0 to region 1 is persisted in both regions after reopen.</summary>
    [Test]
    public static void EntityMovingBetweenRegionsPersistsInBoth()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            using (var world = new HostedWorld(options))
            {
                LoadBoth(world);
                EditBoth(world);
                Entity e = world.Entities.Create();
                world.Entities.Add(e, new PersistentId(1));
                world.Entities.Add(e, new Lane { Value = 0 });
                world.SaveAll();
                world.Entities.Get<Lane>(e).Value = 1;
                world.SaveAll();
                Assert.True(world.LastSaveStagedRegionCount >= 2, "both old and new regions are staged");
            }

            using (var world = new HostedWorld(options))
            {
                LoadBoth(world);
                Assert.Equal(0, CountInLane(world.Entities, 0));
                Assert.Equal(1, CountInLane(world.Entities, 1));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary>A change to a persistent component, with no voxel edit, persists across reopen.</summary>
    [Test]
    public static void PersistentComponentChangePersists()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            Entity created;
            using (var world = new HostedWorld(options))
            {
                LoadBoth(world);
                EditBoth(world);
                created = world.Entities.Create();
                world.Entities.Add(created, new PersistentId(1));
                world.Entities.Add(created, new Lane { Value = 0 });
                world.Entities.Add(created, new Score { Value = 1 });
                world.SaveAll();
                world.Entities.Get<Score>(created).Value = 42;
                world.SaveAll();
                Assert.Equal(1, world.LastSaveStagedRegionCount);
            }

            using (var world = new HostedWorld(options))
            {
                LoadBoth(world);
                int seen = 0;
                foreach (var row in world.Entities.Query().Read<PersistentId>().Build().Each<PersistentId>())
                {
                    Assert.Equal(42, world.Entities.Get<Score>(row.Entity).Value);
                    seen++;
                }

                Assert.Equal(1, seen);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary><see cref="SaveMode.Full"/> stages every loaded region even when nothing changed.</summary>
    [Test]
    public static void FullSaveWritesEverything()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            using var world = new HostedWorld(options);
            LoadBoth(world);
            EditBoth(world);
            world.SaveAll();
            world.SaveAll();
            Assert.Equal(0, world.LastSaveStagedRegionCount);

            world.SaveAll(SaveMode.Full);
            Assert.True(world.LastSaveStagedRegionCount >= 2, "full save stages every loaded region");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static void DeleteRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
