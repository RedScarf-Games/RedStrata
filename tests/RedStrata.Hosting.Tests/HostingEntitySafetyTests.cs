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

/// <summary>Entity moves into non-resident regions and destroys must not lose or resurrect data.</summary>
public static class HostingEntitySafetyTests
{
    /// <summary>Region the test entities live in when <see cref="Tag.Value"/> is 0 or 1.</summary>
    private static readonly RegionPos Near = new(0, 0);

    /// <summary>Region that is far from focus and only resident when focused there.</summary>
    private static readonly RegionPos Far = new(10, 10);

    private static readonly Int3 NearCell = new(1, 5, 1);
    private static readonly Int3 FarCell = new(1300, 5, 1300);

    internal struct Zone
    {
        public int Value;
    }

    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-safety-" + Guid.NewGuid().ToString("N"));
    }

    private static HostedWorldOptions OptionsFor(string root)
    {
        var materials = new MaterialRegistry();
        materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision));
        materials.Freeze();
        var codecs = new ComponentCodecRegistry();
        codecs.Register(ComponentCodec<PersistentId>.Blittable("pid", 1, ComponentCodecFlags.Persistent));
        codecs.Register(ComponentCodec<Zone>.Blittable("zone", 1, ComponentCodecFlags.Persistent));
        codecs.Freeze();
        return new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials)
        {
            Codecs = codecs,
            RegionOf = static (EntityWorld w, Entity e) =>
                w.TryGet<Zone>(e, out Zone z) && z.Value == 1 ? Far : Near,
        };
    }

    private static void LoadAround(HostedWorld world, Int3 cell)
    {
        world.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
        for (int i = 0; i < 10; i++)
        {
            world.Tick();
        }
    }

    /// <summary>Returns the persistent ids of all loaded entities, sorted, with their zone values.</summary>
    private static string Snapshot(EntityWorld w)
    {
        var parts = new List<string>();
        foreach (var row in w.Query().Read<PersistentId>().Read<Zone>().Build().Each<PersistentId, Zone>())
        {
            parts.Add(row.C1.Value + ":" + row.C2.Value);
        }
        parts.Sort(StringComparer.Ordinal);
        return string.Join(",", parts);
    }

    private static void Seed(HostedWorld world, ulong id, int zone)
    {
        Entity e = world.Entities.Create();
        world.Entities.Add(e, new PersistentId(id));
        world.Entities.Add(e, new Zone { Value = zone });
    }

    [Test]
    public static void HostingEntitySafetyMoveIntoNonResidentRegionPersists()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            using (var world = new HostedWorld(options))
            {
                LoadAround(world, FarCell);
                world.Voxels.SetBlock(FarCell, new BlockStateId(1));
                Seed(world, 1, 1);
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, NearCell);
                world.Voxels.SetBlock(NearCell, new BlockStateId(1));
                Seed(world, 2, 0);

                // Move E2 from the loaded near region into the far region, which is not resident.
                Assert.True(world.Entities.TryGetByPersistentId(2, out Entity e2));
                world.Entities.Set(e2, new Zone { Value = 1 });
                world.SaveAll();
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, NearCell);
                Assert.Equal(0, world.Entities.Query().Read<PersistentId>().Build().Count());
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, FarCell);
                Assert.Equal("1:1,2:1", Snapshot(world.Entities));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public static void HostingEntitySafetyFullSaveMovePersists()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            using (var world = new HostedWorld(options))
            {
                LoadAround(world, FarCell);
                world.Voxels.SetBlock(FarCell, new BlockStateId(1));
                Seed(world, 1, 1);
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, NearCell);
                world.Voxels.SetBlock(NearCell, new BlockStateId(1));
                Seed(world, 2, 0);
                Assert.True(world.Entities.TryGetByPersistentId(2, out Entity e2));
                world.Entities.Set(e2, new Zone { Value = 1 });
                world.SaveAll(SaveMode.Full);
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, FarCell);
                Assert.Equal("1:1,2:1", Snapshot(world.Entities));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public static void HostingEntitySafetyDestroyInNonResidentRegionDoesNotResurrect()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            using (var world = new HostedWorld(options))
            {
                LoadAround(world, FarCell);
                world.Voxels.SetBlock(FarCell, new BlockStateId(1));
                Seed(world, 1, 1);
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, NearCell);
                world.Voxels.SetBlock(NearCell, new BlockStateId(1));
                Seed(world, 2, 0);
                Assert.True(world.Entities.TryGetByPersistentId(2, out Entity e2));
                world.Entities.Set(e2, new Zone { Value = 1 });
                world.Entities.Destroy(e2);
                world.SaveAll();
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, FarCell);
                Assert.Equal("1:1", Snapshot(world.Entities));
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, NearCell);
                Assert.Equal(0, world.Entities.Query().Read<PersistentId>().Build().Count());
            }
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
