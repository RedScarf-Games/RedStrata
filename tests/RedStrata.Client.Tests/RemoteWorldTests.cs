using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.Lighting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Physics;
using RedStrata.Replication.Session;
using RedStrata.Server;
using RedStrata.Server.BuiltIn;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Client.Tests;

/// <summary>Joining, the streamed land, other players and the end of a connection.</summary>
public sealed class RemoteWorldTests
{
    private static bool SendBlock(Player p, Int3 cell)
    {
        using var w = new ByteWriter();
        w.WriteI32(cell.X);
        w.WriteI32(cell.Y);
        w.WriteI32(cell.Z);
        return p.World.Send(WalkModule.PutBlock, w.WrittenSpan);
    }

    /// <summary>The whole land of the server arrives over a link that loses a tenth, also the parts that nobody ever edited.</summary>
    [Test]
    public void TheLandArrivesAndFollowsEdits()
    {
        using var rig = new PlayRig(viewRadius: 3);
        for (int i = 0; i < 40; i++) rig.Module.Context.Voxels.SetBlock(new Int3((i * 7) - 40, 26, (i * 11 % 80) - 40), rig.Block);
        rig.SetLink(100, 0.1, 10);
        Player p = rig.Add("alice");
        Assert.Throws<InvalidOperationException>(() => _ = p.World.Voxels);
        Assert.False(p.World.Send(1, [1]));
        Assert.True(rig.RunUntil(() => p.World.State == RemoteState.Playing, 10_000));
        Assert.Equal(60, p.World.TickRate);
        Assert.True(p.World.RoundTripMs is >= 90 and <= 160, p.World.RoundTripMs + " ms");
        for (int x = -1; x <= 1; x++)
        {
            for (int z = -1; z <= 1; z++) Assert.True(p.World.HasChunk(new ChunkPos(x, z)));
        }

        Assert.True(rig.RunUntil(() => p.World.HasChunk(new ChunkPos(3, -3)) && p.World.HasChunk(new ChunkPos(-3, 3)), 5000), "corner missing");
        rig.Run(2000);
        for (int x = -48; x < 64; x++)
        {
            for (int z = -48; z < 64; z++)
            {
                for (int y = 18; y < 28; y++) Assert.Equal(rig.Module.Context.Voxels.Cell(new Int3(x, y, z)), p.World.Voxels.Cell(new Int3(x, y, z)));
            }
        }

        var changed = new List<ChunkPos>();
        p.World.ChunkChanged += changed.Add;
        var cell = new Int3(20, 27, 5);
        long sent = rig.Sim.NowMs;
        Assert.True(SendBlock(p, cell));
        Assert.True(rig.RunUntil(() => !p.World.Voxels.Cell(cell).Material.IsAir, 3000), "edit not seen");
        Console.WriteLine($"       an own edit is seen after {rig.Sim.NowMs - sent} ms");
        Assert.SequenceEqual(new[] { new ChunkPos(1, 0) }, changed.ToArray());
    }

    /// <summary>With equal numbers on both sides every chunk of the view and the ring around it is there and lit, so all can be drawn.</summary>
    [Test]
    public void EqualViewRadiiGiveACompleteView()
    {
        using var rig = new PlayRig(viewRadius: 4);
        using RemoteWorld world = RemoteWorld.Connect(rig.Options("alice") with
        {
            ViewRadius = 4,
            Light = static (in CellInfo cell) => new LightProps(0, cell.Material.IsAir ? (byte)0 : (byte)15),
        });
        bool Complete()
        {
            world.Update();
            if (world.State != RemoteState.Playing) return false;
            for (int i = 0; i < 11 * 11; i++)
            {
                if (!world.Columns.IsReady((i % 11) - 5, (i / 11) - 5)) return false;
            }

            return true;
        }

        for (int i = 0; i < 20_000 && !Complete(); i++)
        {
            rig.Run(1);
            if (i % 100 == 99) Thread.Sleep(1); // the terrain comes from a worker
        }

        Assert.True(Complete());
    }

    /// <summary>
    /// The game sends its own entities. They are numbered with the players, become solid objects at the client before its own steps
    /// are made again, and follow changes.
    /// </summary>
    [Test]
    public void EntitiesOfTheGameArriveAndAreSolid()
    {
        using var rig = new PlayRig();
        EntityWorld entities = rig.Module.Context.Entities;
        Entity Add(double x)
        {
            Entity e = entities.Create();
            entities.Add(e, new Walker { X = x, Y = 30, Z = 8.5 });
            Assert.Equal(rig.Module.Context.Replicate(e), rig.Module.Context.Replicate(e));
            return e;
        }

        Entity early = Add(4.5);
        Player p = rig.Add("alice");
        int asked = 0;
        var solids = new EntitySolids<Walker>(p.World.Entities, p.World.Solids, (Entity e, in Walker w, List<Aabb> boxes) =>
        {
            asked++;
            if (w.Y == 30) boxes.Add(new Aabb(w.Position - new Double3(0.5, 0, 0.5), w.Position + new Double3(0.5, 1, 0.5)));
        });
        p.World.SnapshotArrived += solids.Refresh;
        Assert.True(rig.RunUntil(() => p.World.State == RemoteState.Playing && p.World.Solids.Count == 1, 5000));
        Entity late = Add(12.5);
        Assert.True(rig.RunUntil(() => p.World.Solids.Count == 2, 500));
        Assert.True(entities.Get<NetId>(early).Value != entities.Get<NetId>(late).Value && p.World.Entities.EntityCount == 3);

        // Down onto the first one, past it onto the land, and nothing far away.
        var down = new Double3(0, -2, 0);
        Assert.True(p.World.Pick(new Double3(4.5, 40, 8.5), down, 100, out RaycastHit land, out SolidHit solid));
        Assert.True(!land.Hit && solid.Point.Y == 31 && solids.TryGetEntity(solid.Id, out Entity hit) && p.World.Entities.Get<Walker>(hit).X == 4.5);
        Assert.True(p.World.Pick(new Double3(2.5, 40, 8.5), down, 100, out land, out solid) && land.Hit && solid.Id == 0);
        Assert.Equal(land, p.World.Raycast(new Double3(2.5, 40, 8.5), down, 100));
        Assert.Equal(rig.Module.Context.Voxels.Raycast(new Double3(2.5, 40, 8.5), down, 100, MaterialFlags.Solid), land);
        Assert.False(p.World.Pick(new Double3(2.5, 40, 8.5), down, 5, out _, out _));
        Assert.False(p.World.Raycast(new Double3(200.5, 40, 8.5), down, 100).Hit, "a chunk that did not arrive");
        Assert.False(p.World.Pick(new Double3(double.NaN, 40, 8.5), down, 100, out _, out _) || p.World.Pick(default, down, double.NaN, out _, out _));

        rig.Run(300);
        int before = asked;
        entities.Set(early, new Walker { X = 6.5, Y = 30, Z = 8.5 });
        Assert.True(rig.RunUntil(() => p.World.Pick(new Double3(6.5, 40, 8.5), down, 100, out _, out SolidHit moved) && moved.Id != 0, 500));
        Assert.True(asked - before < 5, "asked for the boxes of entities that did not change"); // the player falls no more
        entities.Destroy(early);
        entities.Set(late, new Walker { X = 12.5, Y = 31, Z = 8.5 });
        Assert.True(rig.RunUntil(() => p.World.Solids.Count == 0, 500));
    }

    /// <summary>What has not arrived cannot be walked into, and own solid objects of the game stop the player too.</summary>
    [Test]
    public void ChunksThatDidNotArriveAreWalls()
    {
        using var rig = new PlayRig();
        Player p = rig.Add("alice");
        Assert.True(rig.RunUntil(() => p.World.HasChunk(new ChunkPos(3, 3)), 5000)); // a view of 2 and the ring around it
        ICollisionSource collision = p.World.Collision;
        var boxes = new List<Aabb>();
        collision.CollectBoxes(new Aabb(new Double3(61, 40, 1), new Double3(63, 42, 2)), boxes);
        Assert.Equal(0, boxes.Count);
        Assert.False(collision.IsSolid(new Int3(63, 40, 1)));
        collision.CollectBoxes(new Aabb(new Double3(63, 40, 1), new Double3(65, 42, 2)), boxes);
        Assert.Equal(1, boxes.Count);
        Assert.Equal(64.0, boxes[0].Min.X);
        Assert.True(collision.IsSolid(new Int3(64, 40, 1)));

        boxes.Clear();
        p.World.Solids.Add([new Aabb(new Double3(4, 40, 4), new Double3(5, 41, 5))], 0);
        collision.CollectBoxes(new Aabb(new Double3(3, 40, 3), new Double3(6, 42, 6)), boxes);
        Assert.Equal(1, boxes.Count);
        Assert.True(collision.IsSolid(new Int3(4, 40, 4)));
    }

    /// <summary>Another player moves evenly, although a twentieth of the snapshots is lost and all arrive at uneven times.</summary>
    [Test]
    public void OthersMoveWithoutJumps()
    {
        foreach (int rate in new[] { 60, 20 })
        {
            using var rig = new PlayRig(rate);
            rig.SetLink(100, 0.05, 10);
            Player a = rig.Add("alice");
            Player b = rig.Add("bob");
            Assert.True(rig.RunUntil(() => a.Body is not null && b.Body is not null, 10_000));
            a.Input = s => PredictionTests.Wander(s, rate) with { Jump = false };
            rig.Run(2000);

            uint id = a.World.Entities.Get<NetId>(Self(a)).Value;
            Pose last = PoseOf(b, id);
            double largest = 0, moved = 0;
            int stood = 0, frames = 0, jumps = 0;
            b.AfterFrame = () =>
            {
                Pose pose = PoseOf(b, id);
                var way = new Double3(pose.Position.X - last.Position.X, 0, pose.Position.Z - last.Position.Z); // steps of 0.5 m go up at once
                largest = Math.Max(largest, way.Length);
                moved += way.Length;
                jumps += way.Length > 0.1 ? 1 : 0;
                stood += way.Length < 0.001 ? 1 : 0;
                frames++;
                last = pose;
            };
            rig.Run(60_000);
            Console.WriteLine($"       {rate} ticks: at most {largest:F3} m in a frame of 7 ms (even: 0.035), {moved:F0} m in all, still in {100.0 * stood / frames:F0} % of the frames");
            Assert.True(jumps <= (rate == 60 ? 0 : 3), jumps + " jumps, " + largest + " m in one frame"); // at 20 ticks three lost in a row are longer than the delay
            Assert.True(moved > 200, moved + " m");
            Assert.True(stood < frames * 0.15, "stands still in between: " + stood + " of " + frames); // it stops for a tenth of the time

            rig.Module.Context.Entities.Get<Walker>(rig.Module.Players[0]).X += 40;
            double x = last.Position.X;
            int between = 0;
            b.AfterFrame = () =>
            {
                double at = PoseOf(b, id).Position.X;
                if (at > x + 5 && at < x + 35) between++;
            };
            rig.Run(1000);
            Assert.Equal(0, between, "a teleport sweeps through the world");
            Assert.True(PoseOf(b, id).Position.X > x + 30);
        }
    }

    private static Entity Self(Player p)
    {
        Assert.True(p.World.TryGetSelf(out Entity self));
        return self;
    }

    private static Pose PoseOf(Player p, uint id)
    {
        Assert.True(p.World.Entities.TryGetByNetId(id, out Entity e) && p.World.TryGetPose(e, out _), "other player not seen");
        p.World.TryGetPose(e, out Pose pose);
        return pose;
    }

    /// <summary>After a teleport the client gets the land there, although its own focus is still at the old place.</summary>
    [Test]
    public void ATeleportBringsItsLand()
    {
        using var rig = new PlayRig();
        rig.SetLink(100, 0.05, 10);
        Player p = rig.Add("alice");
        Assert.True(rig.RunUntil(() => p.Body is not null, 10_000));
        for (int i = 0; i < 6; i++)
        {
            ref Walker w = ref rig.Module.Context.Entities.Get<Walker>(rig.Module.Players[0]);
            w.X = i % 2 == 0 ? 1000.5 : 8.5;
            w.Y = 26;
            rig.Run(i < 4 ? 70 : 3000); // the first ones overtake their chunks
            if (i < 4) continue;
            var center = new ChunkPos(i % 2 == 0 ? 62 : 0, 0);
            for (int x = -2; x <= 2; x++)
            {
                for (int z = -2; z <= 2; z++) Assert.True(p.World.HasChunk(new ChunkPos(center.X + x, center.Z + z)), "chunk missing after teleport " + i);
            }

            Assert.True(p.Body!.State.OnGround != 0, "fell through the land or hangs in a wall");
        }
    }

    /// <summary>The same over real sockets and the system timer, on this machine only.</summary>
    [Test]
    public void APlayerJoinsAndWalksOverUdp()
    {
        using var socket = new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0));
        using var rig = new PlayRig(socket: socket, clock: new MonotonicClock());
        RemoteWorldOptions options = rig.Options("alice");
        using RemoteWorld world = RemoteWorld.Connect(options with
        {
            Server = socket.LocalAddress,
            Trust = AcceptAnyTrustStore.Instance,
            Socket = null,
            Clock = null,
        });
        PredictedBody<Walker, WalkInput>? body = null;
        var watch = Stopwatch.StartNew();
        long ticks = 0;
        int steps = 0;
        while (steps < 60 && watch.ElapsedMilliseconds < 20_000)
        {
            for (; ticks < watch.Elapsed.TotalSeconds * 60; ticks++) rig.Server.Step();
            world.Update();
            if (world.State == RemoteState.Playing) body ??= new PredictedBody<Walker, WalkInput>(world, new WalkRules(() => world.Collision));
            for (int due = world.StepsDue(); due > 0; due--) steps += body!.Step(new WalkInput { Forward = true }) ? 1 : 0;
            Thread.Sleep(1);
        }

        Assert.True(steps >= 60, world.State + " " + world.CloseReason + ", steps " + steps);
        Assert.True(body!.State.Position.Z > WalkModule.Spawn.Z + 3);
        Assert.True(world.LastInputUsed > 40, "server used " + world.LastInputUsed);
    }

    /// <summary>The game gives no hash of its own, and still nobody plays with other materials or another height.</summary>
    [Test]
    public void OtherMaterialsOrAnotherHeightAreRefused()
    {
        using var rig = new PlayRig();
        RemoteWorldOptions good = rig.Options("eve");
        static MaterialRegistry Changed(MaterialRegistry from, MaterialFlags flip, string suffix, bool moreBlocks)
        {
            var made = new MaterialRegistry();
            for (int i = 1; i < from.MaterialCount; i++)
            {
                MaterialDef m = from.Material(new MaterialId((ushort)i));
                made.RegisterMaterial(m.Key + suffix, i == 1 ? m.Flags ^ flip : m.Flags);
            }

            for (int i = 1; i < from.BlockStateCount; i++)
            {
                var id = new BlockStateId((ushort)i);
                made.RegisterBlockState(from.BlockStateKey(id), from.BlockMaterial(id));
            }

            if (moreBlocks) made.RegisterBlockState("one more", new MaterialId(1));
            return made;
        }

        (string What, RemoteWorldOptions Options, bool Fits)[] all =
        [
            ("the same", good with { Materials = Changed(good.Materials, 0, "", false) }, true),
            ("a flag", good with { Materials = Changed(good.Materials, MaterialFlags.Layered, "", false) }, false),
            ("a key", good with { Materials = Changed(good.Materials, 0, "2", false) }, false),
            ("a block", good with { Materials = Changed(good.Materials, 0, "", true) }, false),
            ("the height", good with { Layout = new WorldLayout(-64, 208) }, false),
        ];
        ushort port = 5000;
        foreach ((string what, RemoteWorldOptions options, bool fits) in all)
        {
            using RemoteWorld client = RemoteWorld.Connect(options with { Socket = rig.Sim.CreateEndpoint(1, port++) });
            Assert.True(options.Materials.IsFrozen);
            rig.Run(500, () => client.Update());
            Assert.Equal(fits ? null : (SessionRejectReason?)SessionRejectReason.ContentMismatch, client.Rejected, what);
            Assert.Equal(fits, client.State is RemoteState.Loading or RemoteState.Playing, what);
        }
    }

    [Test]
    public void ARefusedOrUnreachablePlayerIsTold()
    {
        using var rig = new PlayRig();
        using (RemoteWorld other = RemoteWorld.Connect(rig.Options("eve") with { ContentHash = 5 }))
        {
            rig.Run(500, () => other.Update());
            Assert.Equal((RemoteState.Closed, (SessionRejectReason?)SessionRejectReason.ContentMismatch), (other.State, other.Rejected));
            Assert.NotNull(other.CloseReason);
            Assert.Equal(NetReason.Rejected, other.CloseCode);
        }

        using (RemoteWorld distrust = RemoteWorld.Connect(rig.Options("eve") with { Trust = new PinnedTrustStore(BclCryptoProvider.Instance, PlayRig.ServerAddress, new byte[32]) }))
        {
            rig.Run(7000, () => distrust.Update());
            Assert.Equal((RemoteState.Closed, (SessionRejectReason?)null), (distrust.State, distrust.Rejected));
            Assert.Equal(NetReason.AuthFailed, distrust.CloseCode);
        }

        rig.ServerStands = true;
        using (RemoteWorld silent = RemoteWorld.Connect(rig.Options("eve")))
        {
            rig.Run(7000, () => silent.Update());
            Assert.Equal((RemoteState.Closed, NetReason.HandshakeTimeout), (silent.State, silent.CloseCode));
            Assert.Equal(0, silent.StepsDue());
        }

        Assert.Throws<ArgumentException>(() => RemoteWorld.Connect(rig.Options(new string('x', 129))));
        Assert.Throws<ArgumentException>(() => RemoteWorld.Connect(rig.Options("eve") with { ViewRadius = 1 }));
        Assert.Throws<ArgumentException>(() => RemoteWorld.Connect(rig.Options("eve") with { NetConfig = new NetConfig { Mtu = 100 }, Socket = null }));
    }

    /// <summary>The largest square that a server may stream fits twice, as after a teleport.</summary>
    [Test]
    public void TheChunkLimitFitsTheLargestView()
    {
        using var rig = new PlayRig();
        int side = (2 * (32 + GameServerOptions.ViewMarginChunks + GameServerOptions.UnloadHysteresisChunks)) + 1;
        Assert.True(rig.Options("a").MaxChunks >= 2 * side * side);
    }

    /// <summary>A game may leave the world from inside its own handlers.</summary>
    [Test]
    public void TheGameCanLeaveFromAHandler()
    {
        for (int where = 0; where < 2; where++)
        {
            using var rig = new PlayRig();
            RemoteWorld? world = null;
            int calls = 0;
            void Leave()
            {
                if (++calls == 3) world!.Dispose();
            }

            RemoteWorldOptions options = rig.Options("alice");
            world = RemoteWorld.Connect(where == 0 ? options : options with
            {
                PoseOf = (entities, e) =>
                {
                    Leave();
                    return options.PoseOf(entities, e);
                },
            });
            if (where == 0) world.ChunkChanged += _ => Leave();
            rig.Run(2000, () =>
            {
                if (world.State != RemoteState.Closed) world.Update();
            });
            Assert.True(calls >= 3 && world.State == RemoteState.Closed, calls + " calls");
        }
    }

    /// <summary>Leaving frees the workers and the world, whatever the connection was just doing.</summary>
    [Test]
    public void ConnectingAndLeavingOftenKeepsNothing()
    {
        using var rig = new PlayRig();
        rig.SetLink(20, 0.02, 5);
        var worlds = new List<WeakReference>();
        var seen = new HashSet<RemoteState>();
        int threads = 0;
        for (int i = 0; i < 60; i++)
        {
            Visit(rig, i, worlds, seen);
            if (i == 10) threads = Process.GetCurrentProcess().Threads.Count;
        }

        Assert.True(seen.Contains(RemoteState.Connecting) && seen.Contains(RemoteState.Loading) && seen.Contains(RemoteState.Playing), string.Join(", ", seen));
        rig.Run(1000);
        Assert.Equal(0, rig.Server.PlayerCount);
        int now = Process.GetCurrentProcess().Threads.Count;
        Assert.True(now <= threads + 5, threads + " threads became " + now);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        int alive = worlds.FindAll(w => w.IsAlive).Count;
        Assert.True(alive <= 2, alive + " of 60 worlds stay in memory");
    }

    private static void Visit(PlayRig rig, int i, List<WeakReference> worlds, HashSet<RemoteState> seen)
    {
        RemoteWorld world = RemoteWorld.Connect(rig.Options("p" + i) with { WorkerThreads = 2 });
        int length = i * 13 % 320;
        rig.Run(length, () => world.Update());
        seen.Add(world.State);
        if (world.State is RemoteState.Loading or RemoteState.Playing) worlds.Add(new WeakReference(world.Voxels));
        world.Dispose();
        world.Dispose();
        Assert.Equal(RemoteState.Closed, world.State);
        Assert.Throws<ObjectDisposedException>(() => world.Update());
        Assert.False(world.Send(1, [1]));
        rig.Run(50);
    }
}
