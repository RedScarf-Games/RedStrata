using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Terraces.Tests;

/// <summary>Playing on a server: everybody sees the same land, and the server lets nobody do more than the game allows.</summary>
public sealed class OnlineTests
{
    private const int House = 0, Barn = 1;

    [Test]
    public void EverybodySeesTheSameLand()
    {
        using var server = new TestServer();
        TestPlayer ann = server.Join("Ann"), bob = server.Join("Bob");

        // Both at once, over the same land, with roads across the border of a region.
        for (int i = 0; i < 6; i++)
        {
            ann.Stroke(Tool.Dig, -20 + (i * 4), -10, 15, 5 + i, 5);
            bob.Stroke(Tool.Raise, 20 - (i * 4), -12, -10, 8 - i, 7);
            server.Run(0.15);
        }

        ann.Stroke(Tool.Road, -40, 30, 40, 34, 3);
        bob.Stroke(Tool.Road, 3, -50, 3, 45, 2);
        server.Run(1);
        Assert.Equal(Refusal.None, ann.Build(House, -30, 45, 1));
        Assert.Equal(Refusal.None, bob.Build(Barn, 30, 45, 0));
        server.Run(1);
        TestPlayer cid = server.Join("Cid"); // Late.
        server.Run(2);

        Assert.Equal(2, server.Village.Buildings.ToList().Count);
        Assert.Equal(0L, server.Module.Refused);
        Assert.Equal(0L, server.Server.Malformed);
        foreach (TestPlayer player in new[] { ann, bob, cid }) AssertSame(server.Village, player.Village, 60);

        // Of the building that Ann made, everybody has the boxes too: nobody can build there.
        Assert.Equal(Refusal.Building, cid.Village.Plan(House, -30, 45, 1, out _));
        Assert.Equal(Refusal.Road, bob.Village.Plan(House, 0, 32, 1, out _));
    }

    [Test]
    public void HostileOrdersAreRefused()
    {
        using var server = new TestServer();
        TestPlayer eve = server.Join("Eve"), bob = server.Join("Bob");
        server.Run(1);
        ulong before = Hash(server.Village.Voxels, 0, 0, 40);

        // Not what a client of the game writes.
        eve.Send(new Order(Deed.Begin, 0, 0, (byte)Tool.Dig, 17));
        eve.Send(new Order(Deed.Begin, 0, 0, (byte)Tool.Dig, 0));
        eve.Send(new Order(Deed.Begin, 0, 0, (byte)Tool.Water, 1));
        eve.Send(new Order(Deed.Begin, 0, 0, 200, 1));
        eve.Send(new Order(Deed.Build, 0, 0, 200, 0));
        eve.Send(new Order(Deed.Build, 0, 0, House, 4));
        eve.Send(new Order((Deed)77));
        eve.Village.World.Send(Order.Intent, []);
        eve.Village.World.Send(Order.Intent, new byte[500]);
        server.Run(1);
        Assert.Equal(9L, server.Server.Malformed);

        // Too far away.
        eve.Send(new Order(Deed.Begin, 200, 0, (byte)Tool.Dig, 5));
        eve.Send(new Order(Deed.Begin, int.MinValue, int.MaxValue, (byte)Tool.Dig, 5));
        eve.Send(new Order(Deed.Build, 0, -400, House, 0));
        eve.Send(new Order(Deed.Remove, int.MaxValue, int.MaxValue));
        eve.Send(new Order(Deed.MoveTo, int.MaxValue, 0));
        server.Run(1);
        Assert.Equal(5L, server.Module.Refused);

        // Out of order: harmless.
        eve.Send(new Order(Deed.MoveTo, 20, 20));
        eve.Send(new Order(Deed.End));
        eve.Send(new Order(Deed.Undo));
        eve.Send(new Order(Deed.Remove, 5, 5));
        server.Run(1);
        Assert.Equal(5L, server.Module.Refused);
        Assert.Equal(before, Hash(server.Village.Voxels, 0, 0, 40), "nothing has changed");

        // Too much in a short time: some of it is done, and the rest is refused.
        for (int i = 0; i < 30; i++)
        {
            eve.Send(new Order(Deed.Begin, -100, -60 + i, (byte)Tool.Raise, 16));
            eve.Send(new Order(Deed.MoveTo, 100, -60 + i));
        }

        server.Run(1);
        Assert.True(server.Module.Refused > 25, $"refused {server.Module.Refused}");

        // The others play on, and so does she.
        bob.Stroke(Tool.Raise, 0, 20, 10, 20, 3);
        server.Run(1.5);
        eve.Stroke(Tool.Raise, 0, 30, 10, 30, 3);
        server.Run(1);
        Assert.True(server.Village.Voxels.TryGetSurface(5, 20, out _, out MaterialId bobs) && bobs == server.Village.Land.Soil, "Bob has raised it");
        Assert.True(server.Village.Voxels.TryGetSurface(5, 30, out _, out MaterialId hers) && hers == server.Village.Land.Soil, "she too");
        AssertSame(server.Village, bob.Village, 40);
        Assert.Equal(2, server.Server.PlayerCount);
    }

    [Test]
    public void NobodyMovesFasterThanTheServerAllows()
    {
        using var server = new TestServer();
        TestPlayer eve = server.Join("Eve");
        eve.Focus = new Double3(1e300, 0, -1e300);
        server.Run(1);
        double x = eve.Village.Self.X;
        Assert.True(x is > 100 and < Visitor.MaxSpeed, $"at {x}");
        eve.Village.World.SendInput(new byte[16]);
        eve.Focus = new Double3(double.NaN, 0, 0);
        server.Run(0.5);
        Assert.True(server.Server.Malformed > 0, "not a number");
        Assert.Equal(1, server.Server.PlayerCount);
    }

    [Test]
    public void WhoLeavesAndReturnsIsWhereTheyWere()
    {
        using var server = new TestServer();
        TestPlayer ann = server.Join("Ann"), bob = server.Join("Bob");
        ann.Focus = new Double3(50, 0, -30);
        server.Run(1);
        ann.Stroke(Tool.Raise, 50, -30, 60, -30, 5);
        ann.Village.Begin(Tool.Dig, 40, -20, 3); // She leaves in the middle of a stroke.
        server.Run(0.5);
        Assert.False(ann.Village.CanUndo, "not while the stroke goes on");
        server.Leave(ann);
        Assert.Equal(1, server.Server.PlayerCount);

        bob.Focus = new Double3(50, 0, -30);
        server.Run(1);
        Assert.Equal(Refusal.None, bob.Build(House, 55, -10, 0));
        server.Run(1);
        ann = server.Join("Ann");
        server.Run(2);
        Assert.Equal(new Double3(50, 0, -30), ann.Village.Self.Position);
        Assert.False(ann.Village.CanUndo, "the undo is gone");
        AssertSame(server.Village, ann.Village, 40);
        AssertSame(server.Village, bob.Village, 40);

        // The world is saved with the server.
        ulong land = Hash(server.Village.Voxels, 50, -30, 40);
        server.Restart();
        ann = server.Join("Ann");
        server.Run(2);
        Assert.Equal(land, Hash(ann.Village.Voxels, 50, -30, 40));
        Assert.Equal(1, ann.Village.Buildings.ToList().Count);
        AssertSame(server.Village, ann.Village, 40);
    }

    [Test]
    public void AnUndoLeavesWhatOthersHaveBuilt()
    {
        using var server = new TestServer();
        TestPlayer ann = server.Join("Ann"), bob = server.Join("Bob");
        server.Run(1);
        ulong natural = Hash(server.Village.Voxels, -30, 0, 12);
        ann.Stroke(Tool.Raise, 0, 0, 0, 0, 16);
        server.Run(0.5);
        ann.Stroke(Tool.Raise, -30, 0, -30, 0, 9);
        server.Run(0.5);
        Assert.Equal(Refusal.None, bob.Build(House, 0, 0, 0));
        server.Run(0.5);
        Assert.True(ann.Village.CanUndo && bob.Village.CanUndo, "both can undo their own");

        ann.Village.Undo();
        server.Run(0.5);
        Assert.Equal(natural, Hash(server.Village.Voxels, -30, 0, 12), "her last stroke");
        ann.Village.Undo();
        server.Run(0.5);
        Assert.False(ann.Village.CanUndo, "both are undone");
        Building house = server.Village.Buildings.ToList().Single();
        for (int z = house.Z; z < house.Z + house.Depth; z++)
        {
            for (int x = house.X; x < house.X + house.Width; x++)
            {
                Assert.True(server.Village.Voxels.TryGetSurface(x, z, out Fixed top, out _) && top == house.Level, $"the floor at {x}, {z}");
            }
        }

        // Ann removes the house and builds on the same place, and then Bob takes his house back.
        ann.Village.Remove(ann.Village.Buildings.ToList().Single());
        server.Run(0.5);
        Assert.Equal(0, bob.Village.Buildings.ToList().Count);
        Assert.Equal(Refusal.None, bob.Build(Barn, 0, 0, 0));
        server.Run(0.5);
        ann.Village.Undo();
        server.Run(0.5);
        Assert.Equal(Barn, server.Village.Buildings.ToList().Single().Kind);
        AssertSame(server.Village, ann.Village, 40);
        AssertSame(server.Village, bob.Village, 40);
    }

    [Test]
    public void AWholeVillageArrives()
    {
        using var server = new TestServer();
        TestPlayer ann = server.Join("Ann");
        for (int i = 0; i < 100; i++)
        {
            if (server.Village.Plan(House, (i % 10 * 20) - 90, (i / 10 * 20) - 90, 0, out Building plan) == Refusal.None) server.Village.Build(plan);
        }

        server.Run(3);
        Assert.True(server.Village.Buildings.ToList().Count > 80, "there is a village");
        Assert.Equal(server.Village.Buildings.ToList().Count, ann.Village.Buildings.ToList().Count);
    }

    [Test]
    public void SlopesAreTheSameForEverybody()
    {
        using var server = new TestServer(smooth: true);
        TestPlayer ann = server.Join("Ann");
        server.Run(1);
        ann.Stroke(Tool.Raise, 0, 0, 12, 4, 5);
        server.Run(1);
        Assert.Equal(Refusal.None, ann.Build(House, -20, 10, 0));
        server.Run(1);
        AssertSame(server.Village, ann.Village, 40);
        for (int i = 0; i < 400; i++)
        {
            (double x, double z) = ((i % 20 * 2.3) - 22, (i / 20 * 2.3) - 22);
            Assert.Equal(Heights.At(server.Village.Voxels, x, z), Heights.At(ann.Village.Voxels, x, z), $"the ground at {x}, {z}");
        }
    }

    [Test]
    public void NobodyComesInWithLandOfAnotherShape()
    {
        using var stepped = new TestServer();
        Assert.Equal(SessionRejectReason.ContentMismatch, stepped.TryJoin("Ann", smooth: true).Village.World.Rejected);
        stepped.Join("Bob");
        using var sloped = new TestServer(smooth: true);
        Assert.Equal(SessionRejectReason.ContentMismatch, sloped.TryJoin("Ann", smooth: false).Village.World.Rejected);
    }

    /// <summary>Compares every column with its layers and its road, and the buildings.</summary>
    private static void AssertSame(Village server, RemoteVillage client, int reach)
    {
        Int3 at = client.Self.Position.FloorToCell();
        int different = 0;
        for (int z = at.Z - reach; z <= at.Z + reach; z++)
        {
            for (int x = at.X - reach; x <= at.X + reach; x++)
            {
                if (!client.IsLoaded(x, z) || server.Roads[x, z] != client.Land.Roads[x, z]
                    || !server.Voxels.ColumnSpans(x, z).AsSpan().SequenceEqual(client.Voxels.ColumnSpans(x, z)))
                {
                    different++;
                }
            }
        }

        Assert.Equal(0, different, "columns that differ");
        Assert.SequenceEqual(Sorted(server.Buildings), Sorted(client.Buildings));

        static Building[] Sorted(Buildings buildings) => buildings.ToList().OrderBy(b => b.Id).ToArray();
    }

    private static ulong Hash(VoxelWorld land, int x, int z, int reach)
    {
        ulong hash = 0;
        for (int cz = z - reach; cz <= z + reach; cz++)
        {
            for (int cx = x - reach; cx <= x + reach; cx++)
            {
                foreach (TerrainSpan span in land.ColumnSpans(cx, cz)) hash = RedStrata.Core.Determinism.Hash64.Mix(hash, (long)span.Raw + ((long)span.Fill << 40));
            }
        }

        return hash;
    }
}
