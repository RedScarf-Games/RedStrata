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

/// <summary>Entity section persistence and load accounting through <see cref="HostedWorld"/>.</summary>
public static class HostingPersistenceTests
{
    internal struct Tag
    {
        public int Value;
    }

    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-persist-" + Guid.NewGuid().ToString("N"));
    }

    /// <summary>With writebacks that finish within their tick, so that a test can count ticks.</summary>
    internal static HostedWorldOptions OptionsForRoot(string root) => OptionsFor(root) with { BlockOnWrites = true };

    private static HostedWorldOptions OptionsFor(string root)
    {
        var materials = new MaterialRegistry();
        materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision));
        materials.Freeze();
        var codecs = new ComponentCodecRegistry();
        codecs.Register(ComponentCodec<PersistentId>.Blittable("pid", 1, ComponentCodecFlags.Persistent));
        codecs.Register(ComponentCodec<Tag>.Blittable("tag", 1, ComponentCodecFlags.Persistent));
        codecs.Freeze();
        return new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials)
        {
            Codecs = codecs,
            RegionOf = static (EntityWorld w, Entity e) => new RegionPos(0, 0),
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

    private static int CountEntities(EntityWorld w)
    {
        int n = 0;
        foreach (var row in w.Query().Read<PersistentId>().Build().Each<PersistentId>())
        {
            n++;
        }

        return n;
    }

    /// <summary>Removing every persistent entity from a region must persist the removal across reopen.</summary>
    [Test]
    public static void EntityRemovalPersistsAcrossReopen()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = OptionsFor(root);
            var cell = new Int3(1, 5, 1);
            using (var world = new HostedWorld(options))
            {
                LoadAround(world, cell);
                world.Voxels.SetBlock(cell, new BlockStateId(1));
                for (ulong pid = 1; pid <= 3; pid++)
                {
                    Entity e = world.Entities.Create();
                    world.Entities.Add(e, new PersistentId(pid));
                    world.Entities.Add(e, new Tag { Value = (int)pid });
                }
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, cell);
                Assert.Equal(3, CountEntities(world.Entities));
                foreach (var row in world.Entities.Query().Read<PersistentId>().Build().Each<PersistentId>())
                {
                    world.Entities.Destroy(row.Entity);
                }
            }

            using (var world = new HostedWorld(options))
            {
                LoadAround(world, cell);
                Assert.Equal(0, CountEntities(world.Entities));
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
