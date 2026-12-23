using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Tests;

/// <summary>Integration tests for GameServer connect, replication and intents.</summary>
public sealed class ServerGameTests
{
    /// <summary>Steps until the client is accepted, failing the test after the bound.</summary>
    internal static void JoinUntilReady(ServerGameHarness h, ServerGameClient c, int maxSteps = 300)
    {
        for (int i = 0; i < maxSteps && !c.IsReady; i++) h.Step();
        Assert.True(c.IsReady, "client did not become ready: " + c.Session.RejectReason);
    }

    /// <summary>Returns the replicated entity for a net id on a client, or fails.</summary>
    internal static Entity EntityFor(ServerGameClient c, uint netId)
    {
        Assert.True(c.Mirror.TryGetEntity(netId, out Entity e), "entity " + netId + " not mirrored");
        return e;
    }

    /// <summary>Connect yields Welcome with nonzero NetId and server tick.</summary>
    [Test]
    public void ServerGameConnectYieldsWelcome()
    {
        using var h = new ServerGameHarness();
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        h.Step(5);
        Assert.True(c.Session.Welcome.NetId != 0, "NetId is zero");
        Assert.True(c.Session.Welcome.ServerTick > 0, "server tick is zero");
    }

    /// <summary>An edit made before connecting reaches the client world.</summary>
    [Test]
    public void ServerGameEditNearSpawnReachesClient()
    {
        string root = ServerGameRig.NewRoot();
        var cell = new Int3(8, 9, 8);
        ServerGameRig.SeedBlock(root, cell);
        using var h = new ServerGameHarness(root: root);
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        for (int i = 0; i < 300 && c.Voxels.Cell(cell).Block != h.Stone; i++) h.Step();
        Assert.True(c.Voxels.Cell(cell).Block == h.Stone, "seeded block not received");
    }

    /// <summary>With a wide view the server keeps all of it in memory, or the client would see terrain without its edits.</summary>
    [Test]
    public void ServerGameEditAtTheEdgeOfAWideViewReachesClient()
    {
        string root = ServerGameRig.NewRoot();
        var cell = new Int3(20 * 16 + 8, 9, 8);
        ServerGameRig.SeedBlock(root, cell);
        using var h = new ServerGameHarness(root: root, viewRadius: 20);
        var c = h.AddClient("alice", 5000, acceptRadius: 20);
        JoinUntilReady(h, c);
        for (int i = 0; i < 300 && c.Voxels.Cell(cell).Block != h.Stone; i++) h.Step();
        Assert.True(c.Voxels.Cell(cell).Block == h.Stone, "edit in view not received");
    }

    /// <summary>The own player entity replicates with the spawn position.</summary>
    [Test]
    public void ServerGameOwnPlayerReplicatesPosition()
    {
        using var h = new ServerGameHarness();
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        h.Step(5);
        Entity e = EntityFor(c, c.Session.Welcome.NetId);
        Assert.True(c.Entities.TryGet(e, out ServerGamePos p), "position component missing");
        Assert.Near(ServerGameRig.Spawn.X, p.X, 0.01);
        Assert.Near(ServerGameRig.Spawn.Y, p.Y, 0.01);
        Assert.Near(ServerGameRig.Spawn.Z, p.Z, 0.01);
    }

    /// <summary>Client intent reaches the module handler with its payload.</summary>
    [Test]
    public void ServerGameIntentReachesModule()
    {
        using var h = new ServerGameHarness();
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        var body = new byte[] { ServerGameModule.RecordType, 1, 2, 3 };
        Assert.True(c.SendIntent(body), "intent not sent");
        h.Step(5);
        Assert.Equal(1, h.Module.RecordCount);
        Assert.SequenceEqual(new byte[] { 1, 2, 3 }, h.Module.LastPayload);
    }

    /// <summary>More intents at once than the server takes: some are refused, and every one that was not arrives.</summary>
    [Test]
    public void ServerGameNoIntentVanishes()
    {
        using var h = new ServerGameHarness();
        h.Sim.Options.LatencyMs = 40;
        h.Sim.Options.Loss = 0.05;
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        int accepted = 0, refused = 0;
        for (int i = 0; i < 1000; i++)
        {
            for (int k = 0; k < 40 && i < 500; k++)
            {
                if (c.SendIntent([ServerGameModule.RecordType, 1])) accepted++;
                else refused++;
            }

            h.Step();
        }

        Assert.True(accepted > 3000 && refused > 1000, accepted + " accepted, " + refused + " refused");
        Assert.Equal((accepted, 0L), (h.Module.RecordCount, h.Server.Dropped));
    }

    /// <summary>The game gives entities of its own to the clients, beside the players and in greater number than by default.</summary>
    [Test]
    public void ServerGameEntitiesOfTheGameReplicate()
    {
        uint[] ids = new uint[100];
        using var h = new ServerGameHarness(extraModules: [new CallModule(ctx =>
        {
            for (int i = 0; i < ids.Length; i++)
            {
                Entity e = ctx.Entities.Create();
                ctx.Entities.Add(e, new ServerGamePos { X = i * 2, Y = 10 });
                ids[i] = ctx.Replicate(e);
            }
        })], nearestK: 64, interestRadius: 150);
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        h.Step(100);
        int seen = 0;
        foreach (uint id in ids) seen += c.Mirror.TryGetEntity(id, out Entity e) && c.Entities.Get<ServerGamePos>(e).Y == 10 ? 1 : 0;
        Assert.True(seen is 63 or 64 && Array.IndexOf(ids, c.Session.Welcome.NetId) < 0, seen + " entities");

        foreach (int nearest in new[] { 0, 257 }) Assert.Throws<ArgumentOutOfRangeException>(() => new ServerGameHarness(nearestK: nearest));
        foreach (double radius in new[] { 0, -1, double.NaN, double.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>(() => new ServerGameHarness(interestRadius: radius));
    }

    /// <summary>With ReplicateAll the game names no entity: neither what is there, nor what comes later or with a region.</summary>
    [Test]
    public void ServerGameReplicatesAllOfAComponent()
    {
        string root = ServerGameRig.NewRoot();
        GameServerContext? context = null;
        var module = new CallModule(ctx =>
        {
            context = ctx;
            ctx.ReplicateAll<ServerGamePos>();
            ctx.ReplicateAll<ServerGamePos>(); // twice is no harm
        });
        static Entity Make(EntityWorld world, ulong id, double x)
        {
            Entity e = world.Create();
            world.Add(e, new PersistentId(id));
            world.Add(e, new ServerGamePos { X = x, Y = 10 });
            return e;
        }

        static double[] Seen(ServerGameClient client)
        {
            var places = new List<double>();
            foreach (var row in client.Entities.Query().With<NetId>().With<ServerGamePos>().Build().Each<NetId, ServerGamePos>())
                if (row.C1.Value != client.Session.Welcome.NetId) places.Add(row.C2.X);
            places.Sort();
            return places.ToArray();
        }

        using (var h = new ServerGameHarness(root: root, extraModules: [module]))
        {
            Assert.Throws<InvalidOperationException>(() => context!.ReplicateAll<ServerGamePos>());
            EntityWorld world = h.Server.Entities;
            Make(world, 1, 1);
            Entity plain = world.Create();
            var c = h.AddClient("alice", 5000);
            JoinUntilReady(h, c);
            h.Step(20);
            Assert.SequenceEqual(new[] { 1.0 }, Seen(c));

            // New ones have their id in the snapshot of the same tick.
            Entity second = Make(world, 2, 2);
            Entity third = Make(world, 3, 3);
            h.Server.Step();
            Assert.True(world.Has<NetId>(second) && world.Has<NetId>(third) && !world.Has<NetId>(plain));
            h.Step(20);
            Assert.SequenceEqual(new[] { 1.0, 2.0, 3.0 }, Seen(c));

            world.Destroy(second);
            h.Step(20);
            Assert.SequenceEqual(new[] { 1.0, 3.0 }, Seen(c));

            using NoGcScope noGc = NoGcScope.Enter();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) context!.ReplicateNew();
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        using (var h = new ServerGameHarness(root: root, extraModules: [module]))
        {
            var c = h.AddClient("bob", 5000);
            JoinUntilReady(h, c);
            h.Step(100);
            Assert.SequenceEqual(new[] { 1.0, 3.0 }, Seen(c));
        }
    }

    /// <summary>The game hears of a player who leaves while the entity is still there, and what it changes is saved.</summary>
    [Test]
    public void ServerGameTellsWhenAPlayerLeft()
    {
        var left = new List<(Entity Entity, double X)>();
        using var h = new ServerGameHarness(extraModules: [new CallModule(ctx =>
        {
            ctx.PlayerLeft += entity =>
            {
                ref ServerGamePos p = ref ctx.Entities.Get<ServerGamePos>(entity);
                left.Add((entity, p.X));
                p.X = 5;
            };
            ctx.PlayerLeft += _ => throw new InvalidOperationException("the game");
        })]);
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        h.Step(5);
        Assert.Equal(0, left.Count);
        c.Net.Disconnect(NetReason.Graceful);
        h.Step(50);
        Assert.Equal((0, 1), (h.Server.PlayerCount, left.Count));
        Assert.True(left[0] == (h.Module.Spawned[0], ServerGameRig.Spawn.X) && !h.Server.Entities.IsAlive(left[0].Entity));

        var again = h.AddClient("alice", 5001);
        JoinUntilReady(h, again);
        Assert.Equal(5.0, h.Server.Entities.Get<ServerGamePos>(h.Module.Spawned[1]).X);
    }

    private sealed class CallModule(Action<GameServerContext> register) : IGameModule
    {
        public void Register(GameServerContext ctx) => register(ctx);
    }

    private sealed class StepModule : IGameModule
    {
        public void Register(GameServerContext ctx) =>
            ctx.OnInput((player, input) =>
            {
                if (input.Length > 0) ctx.Entities.Get<ServerGamePos>(player).X += input[0] / 16.0;
            });
    }

    /// <summary>Every snapshot shows the inputs up to the number it names, and no other, on a link that loses and reorders.</summary>
    [Test]
    public void ServerGameSnapshotNamesTheInputsItShows()
    {
        using var h = new ServerGameHarness(extraModules: [new StepModule()]);
        h.Sim.Options.LatencyMs = 50;
        h.Sim.Options.JitterMs = 10;
        h.Sim.Options.Loss = 0.05;
        h.Sim.Options.Reorder = 0.05;
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        long seen = 0;
        double? start = null; // the queue starts with the newest inputs, so a few at the start may not count
        int checks = 0;
        int waited = 0;
        for (int i = 0; i < 1500; i++)
        {
            Assert.Equal((ulong)i + 1, c.Session.SendInput([1]));
            h.Step();
            if (c.Mirror.LastApplied == seen || !c.Mirror.TryGetEntity(c.Session.Welcome.NetId, out Entity e)) continue;
            seen = c.Mirror.LastApplied;
            if (c.Mirror.LastInput == 0) continue;
            double x = c.Entities.Get<ServerGamePos>(e).X;
            start ??= x - (c.Mirror.LastInput / 16.0);
            Assert.True(ServerGameRig.Spawn.X - start < 1, "too many inputs left out at the start");
            Assert.Equal(start + (c.Mirror.LastInput / 16.0), x);
            if (c.Mirror.InputsWaiting is not null) waited++;
            checks++;
        }

        Assert.True(checks > 1000 && waited == checks, checks + " snapshots, " + waited + " with inputs in use");
        Assert.True(c.Mirror.LastInput + 20 > c.Session.LastInputSent, "the server is behind");
    }

    /// <summary>Five inputs for each tick do not make a player faster, and without inputs it stands.</summary>
    [Test]
    public void ServerGameTakesOneInputPerTick()
    {
        using var h = new ServerGameHarness(extraModules: [new StepModule()]);
        var c = h.AddClient("alice", 5000);
        JoinUntilReady(h, c);
        ref ServerGamePos At() => ref h.Server.Context.Entities.Get<ServerGamePos>(h.Module.Spawned[0]);
        for (int i = 0; i < 200; i++)
        {
            for (int n = 0; n < 5; n++) c.Session.SendInput([1]);
            h.Step();
        }

        double moved = (At().X - ServerGameRig.Spawn.X) * 16;
        Assert.True(moved is > 190 and <= 200, moved + " moves in 200 ticks");
        h.Step(50);
        double end = At().X;
        h.Step(50);
        Assert.Equal(end, At().X);
        Assert.Equal(0L, h.Server.Malformed);
    }

    /// <summary>A second client sees the first player's entity.</summary>
    [Test]
    public void ServerGameSecondClientSeesFirstPlayer()
    {
        using var h = new ServerGameHarness();
        var a = h.AddClient("alice", 5000);
        JoinUntilReady(h, a);
        uint aNet = a.Session.Welcome.NetId;
        var b = h.AddClient("bob", 5001);
        JoinUntilReady(h, b);
        for (int i = 0; i < 300 && !b.Mirror.TryGetEntity(aNet, out _); i++) h.Step();
        Assert.True(b.Mirror.TryGetEntity(aNet, out _), "second client does not see first player");
    }
}
