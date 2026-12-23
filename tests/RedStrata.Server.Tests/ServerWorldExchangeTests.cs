using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Gameplay;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>One save directory is used by a <see cref="GameServer"/> and by a local <see cref="GameWorld"/> in turn.</summary>
public static class ServerWorldExchangeTests
{
    /// <summary>Two places in different regions. Each has a block edit and an entity.</summary>
    private static readonly Int3 Near = new(10, 30, 10);
    private static readonly Int3 Far = new(1000, 30, -1000);

    /// <summary>Two more places, where no block is edited. Entity 4 is made in the first and moves to the second.</summary>
    private static readonly Int3 Bare = new(-1000, 30, 0);
    private static readonly Int3 BareNext = new(-1000, 30, 1000);

    private sealed class Flat(MaterialId stone) : HeightGenerator("exchange:flat", 1)
    {
        protected override int HeightAt(ulong seed, int x, int z) => 10;
        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => stone;
    }

    /// <summary>Options as a game writes them. RegionOf is left out for the server, which derives it from PositionOf.</summary>
    private static GameWorldOptions Options(string root, bool local)
    {
        var blocks = new BlockSet();
        MaterialId stone = blocks.Add("exchange:stone", 0x808080);
        return new GameWorldOptions(root, 9, blocks.Registry, new Flat(stone))
        {
            ViewRadius = 2,
            StepsPerSecond = 20,
            Codecs = local ? ServerGameRig.CreateCodecs() : null,
            RegionOf = local ? RegionOf : null,
        };
    }

    private static RegionPos RegionOf(EntityWorld entities, Entity entity)
    {
        ServerGamePos p = entities.Get<ServerGamePos>(entity);
        return WorldLayout.RegionOfCell((int)Math.Floor(p.X), (int)Math.Floor(p.Z));
    }

    /// <summary>Opens the directory in one of the two hosts, runs a few ticks and closes it, which saves.</summary>
    private static void Use(string root, bool server, Action<GameWorld> body)
    {
        if (server)
        {
            using var harness = new ServerGameHarness(world: Options(root, local: false).ToHostedOptions());
            body(GameWorld.Attach(harness.Server.Context.World));
            harness.Step(3);
        }
        else
        {
            using GameWorld world = GameWorld.Open(Options(root, local: true));
            body(world);
            for (int i = 0; i < 3; i++) world.Step(Near.ToDouble3());
            Assert.True(world.Save().Ok);
        }
    }

    private static void Put(GameWorld world, Int3 cell, ulong id)
    {
        world.LoadArea(cell.ToDouble3());
        if (cell != Bare) world.Voxels.Fill(cell, new MaterialId(1));
        Entity entity = world.Hosted.Entities.Create();
        world.Hosted.Entities.Add(entity, new PersistentId(id));
        world.Hosted.Entities.Add(entity, new ServerGamePos { X = cell.X + 0.5, Y = cell.Y, Z = cell.Z + 0.25 });
    }

    private static void Check(GameWorld world, Int3 cell, ulong id)
    {
        Assert.False(world.Hosted.Entities.TryGetByPersistentId(id, out _), "stored in the region of another place");
        world.LoadArea(cell.ToDouble3());
        Assert.Equal(new MaterialId((ushort)(cell == Bare || cell == BareNext ? 0 : 1)), world.Voxels.Cell(cell).Material);
        Assert.True(world.Hosted.Entities.TryGetByPersistentId(id, out Entity entity), "entity " + id + " is missing");
        ServerGamePos p = world.Hosted.Entities.Get<ServerGamePos>(entity);
        Assert.Equal(new Double3(cell.X + 0.5, cell.Y, cell.Z + 0.25), new Double3(p.X, p.Y, p.Z));
        Assert.Equal(0, world.DamagedRegions.Count);
    }

    [Test]
    public static void AWorldMovesBetweenAServerAndALocalGame()
    {
        foreach (bool serverFirst in new[] { true, false })
        {
            string root = ServerGameRig.NewRoot();
            try
            {
                Use(root, serverFirst, world =>
                {
                    Put(world, Near, 1);
                    Put(world, Far, 2);
                    Put(world, Bare, 4);
                });
                byte[] identity = Identity(root);

                Use(root, !serverFirst, world =>
                {
                    Check(world, Near, 1);
                    Check(world, Far, 2);

                    // The second host changes something too: one entity goes, another comes.
                    Assert.True(world.Hosted.Entities.TryGetByPersistentId(1, out Entity gone));
                    world.Hosted.Entities.Destroy(gone);
                    Put(world, Near + new Int3(3, 0, 0), 3);

                    Check(world, Bare, 4);
                    Assert.True(world.Hosted.Entities.TryGetByPersistentId(4, out Entity walker));
                    world.Hosted.Entities.Get<ServerGamePos>(walker).Z += BareNext.Z - Bare.Z;
                });

                Use(root, serverFirst, world =>
                {
                    Check(world, Near + new Int3(3, 0, 0), 3);
                    Assert.False(world.Hosted.Entities.TryGetByPersistentId(1, out _), "a removed entity came back");
                    Assert.Equal(new MaterialId(1), world.Voxels.Cell(Near).Material);
                    Check(world, Far, 2);
                    world.LoadArea(Bare.ToDouble3());
                    Check(world, BareNext, 4);
                });
                Assert.SequenceEqual(identity, Identity(root));

                // A game that saves no entities leaves the stored ones alone.
                using (GameWorld world = GameWorld.Open(Options(root, local: true) with { Codecs = null }))
                {
                    world.LoadArea(Far.ToDouble3());
                    world.Voxels.Fill(Far + new Int3(1, 0, 0), new MaterialId(1));
                    Assert.True(world.Save().Ok);
                }

                Use(root, serverFirst, world => Check(world, Far, 2));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static byte[] Identity(string root)
    {
        string[] files = Directory.GetFiles(Path.Combine(root, "globals"), "world.*");
        Assert.Equal(1, files.Length);
        return File.ReadAllBytes(files[0]);
    }
}
