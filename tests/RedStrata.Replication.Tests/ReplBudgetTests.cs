using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Replication.Chunks;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Tests;

/// <summary>Units close to the byte budget, and what a tick costs beside them.</summary>
public sealed class ReplBudgetTests
{
    private static ReplicationOptions Options(int budget) =>
        new() { NearestK = 256, InterestRadius = 500, ByteBudget = budget };

    private static Entity SpawnBig(ReplServer server)
    {
        Entity e = server.World.Create();
        server.World.Add(e, new Big { Value = 1 });
        server.Replicator.AssignNetId(e);
        return e;
    }

    [Test]
    public void AnEntityThatNeverFitsBesideTheOwnOneStillGetsItsPlace()
    {
        foreach (int budget in new[] { 470, 480, 490, 500 })
        foreach (bool late in new[] { false, true })
        {
            string name = $"budget {budget}, late {late}";
            var link = new ReplLink(Options(budget));
            Entity own = link.Server.Spawn(0, 0, 0, 0);
            link.Client.View.OwnerNetId = link.Server.NetIdOf(own);
            Entity other = default;
            if (!late) other = SpawnBig(link.Server);
            int lastWithout = -100, oldest = 0;
            for (int tick = 1; tick <= 1000; tick++)
            {
                if (late && tick == 20) other = SpawnBig(link.Server);
                link.Client.View.LastInput = (ulong)tick;
                link.Server.World.Set(own, new Pos { Y = tick });
                link.Server.World.Set(own, new Hp { Value = tick });
                if (tick >= 20) link.Server.World.Set(other, new Big { Value = tick });
                link.Tick();

                EntityMirror mirror = link.Client.Mirror;
                Assert.True(mirror.TryGetEntity(link.Client.View.OwnerNetId, out Entity mine), name);
                int shown = mirror.World.Get<Hp>(mine).Value;
                Assert.Equal((ulong)shown, mirror.LastInput, name + ": LastInput belongs to the own state");
                Assert.Equal((double)shown, mirror.World.Get<Pos>(mine).Y, name);
                if (shown != tick)
                {
                    Assert.True(tick - lastWithout >= 8, $"{name}: snapshots {lastWithout} and {tick} lack the own state");
                    lastWithout = tick;
                }

                if (tick < 100) continue;
                Assert.True(mirror.TryGetEntity(link.Server.NetIdOf(other), out Entity seen), name + ": never seen");
                oldest = Math.Max(oldest, tick - mirror.World.Get<Big>(seen).Value);
            }

            Assert.True(oldest <= 40, $"{name}: a value is {oldest} ticks old");
            Assert.Equal(0L, link.Server.Replicator.OversizedEntities);
        }
    }

    [Test]
    public void ALossBurstDoesNotFreezeAnEntityAboveTheBudget()
    {
        foreach (bool owned in new[] { false, true })
        {
            var link = new ReplLink(Options(445));
            Entity e = link.Server.Spawn(0, 0, 0, 7);
            if (owned) link.Client.View.OwnerNetId = link.Server.NetIdOf(e);
            link.Run(20);
            link.Server.World.Add(e, new Big { Value = 5 });
            for (int i = 0; i < 3; i++) link.Lost.Add(link.Sent + i);
            ulong input = 0;
            for (int tick = 1; tick <= 60; tick++)
            {
                link.Client.View.LastInput = (ulong)tick;
                link.Server.World.Set(e, new Pos { Y = tick });
                link.Tick();
                if (!owned || link.Client.Mirror.LastInput == input || tick <= 3) continue;
                input = link.Client.Mirror.LastInput;
                Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(e), out Entity now));
                Assert.Equal((double)input, link.Client.Mirror.World.Get<Pos>(now).Y, "LastInput without its state");
            }

            Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(e), out Entity seen));
            Assert.Equal(5, link.Client.Mirror.World.Get<Big>(seen).Value);
            Assert.True(link.Client.Mirror.World.Get<Pos>(seen).Y >= 57, "the position stands still");
            if (owned) Assert.True(input >= 57, "LastInput stands still at " + input);
        }
    }

    [Test]
    public void ManyDespawnsOnTheirWayLeaveRoomForThoseThatMove()
    {
        const int Delay = 40;
        var link = new ReplLink(Options(1100)) { AckDelay = Delay };
        var still = new List<Entity>();
        var movers = new Entity[20];
        for (int i = 0; i < 200; i++) still.Add(link.Server.Spawn(i, 0, 100, 0));
        for (int i = 0; i < movers.Length; i++) movers[i] = link.Server.Spawn(i, 0, 0, 0);
        for (int tick = 1; tick <= 300; tick++)
        {
            if (tick == 200)
            {
                foreach (Entity e in still) link.Server.World.Destroy(e);
            }

            foreach (Entity e in movers)
            {
                link.Server.World.Set(e, new Hp { Value = tick });
                link.Server.World.Set(e, new Pos { Y = tick * 0.1 });
            }

            link.Tick();
            if (tick < 150) continue;
            foreach (Entity e in movers)
            {
                Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(e), out Entity seen));
                int age = tick - link.Client.Mirror.World.Get<Hp>(seen).Value;
                // The snapshot with the first sending of the despawns has less room.
                if (tick - Delay / 2 != 200) Assert.Equal(Delay / 2, age, "tick " + tick);
            }
        }

        link.Settle();
        Assert.Equal(movers.Length, link.Client.Mirror.World.EntityCount);
    }

    [Test]
    public void LargeUnitsAtSmallBudgetsConverge()
    {
        for (ulong seed = 1; seed <= 40; seed++)
        {
            // The own entity fits the budget by itself, but not beside another large one.
            int budget = 490 + (int)(seed % 8) * 9;
            var link = new ReplLink(Options(budget), seed)
            {
                AckDelay = (int)(seed % 3) * 7,
                LossPercent = (int)(seed % 4) * 12,
                Reorder = seed % 2 == 0,
            };
            var alive = new List<Entity>();
            for (int i = 0; i < 6; i++) alive.Add(link.Server.Spawn(i, 0, 0, 0));
            link.Client.View.OwnerNetId = link.Server.NetIdOf(alive[0]);
            var history = new (int Hp, int? Big)[201];
            string name = $"seed {seed}, budget {budget}";
            link.Applied = () =>
            {
                EntityMirror mirror = link.Client.Mirror;
                int input = (int)mirror.LastInput;
                if (input == 0 || input >= history.Length) return;
                Assert.True(mirror.TryGetEntity(link.Client.View.OwnerNetId, out Entity mine), name);
                Assert.Equal((double)input, mirror.World.Get<Pos>(mine).Y, name);
                Assert.Equal(history[input].Hp, mirror.World.Get<Hp>(mine).Value, $"{name}, input {input}");
                Assert.Equal(history[input].Big, mirror.World.Has<Big>(mine) ? mirror.World.Get<Big>(mine).Value : null, $"{name}, input {input}");
            };
            for (int tick = 1; tick <= 200; tick++)
            {
                if (seed % 3 == 0 && tick % 37 == 0)
                {
                    for (int i = 0; i < 6; i++) link.Lost.Add(link.Sent + i);
                }

                link.Client.View.LastInput = (ulong)tick;
                link.Server.World.Set(alive[0], new Pos { Y = tick });
                for (int step = 0; step < 3; step++)
                {
                    Entity e = alive[link.Roll(alive.Count)];
                    switch (link.Roll(4))
                    {
                        case 0:
                            if (!link.Server.World.Has<Big>(e)) link.Server.World.Add(e, new Big { Value = tick });
                            else link.Server.World.Set(e, new Big { Value = tick });
                            break;
                        case 1:
                            if (link.Server.World.Has<Big>(e)) link.Server.World.Remove<Big>(e);
                            break;
                        default:
                            link.Server.World.Set(e, new Hp { Value = tick });
                            break;
                    }
                }

                EntityWorld world = link.Server.World;
                history[tick] = (world.Get<Hp>(alive[0]).Value, world.Has<Big>(alive[0]) ? world.Get<Big>(alive[0]).Value : null);
                link.Tick();
            }

            link.Settle();
            Assert.Equal(0L, link.Server.Replicator.OversizedEntities, name);
            foreach (Entity source in alive)
            {
                Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(source), out Entity seen), name + ": missing");
                EntityWorld shown = link.Client.Mirror.World;
                Assert.Equal(link.Server.World.Get<Hp>(source).Value, shown.Get<Hp>(seen).Value, name);
                Assert.Equal(link.Server.World.Get<Pos>(source).Y, shown.Get<Pos>(seen).Y, name);
                Assert.Equal(link.Server.World.Has<Big>(source), shown.Has<Big>(seen), name);
                if (shown.Has<Big>(seen)) Assert.Equal(link.Server.World.Get<Big>(source).Value, shown.Get<Big>(seen).Value, name);
            }
        }
    }

    /// <summary>Spawns an entity and lets it grow above one packet, a confirmed component at a time.</summary>
    private static Entity SpawnGrown(ReplLink link, bool owned)
    {
        Entity e = link.Server.Spawn(0, 0, 0, 1);
        if (owned) link.Client.View.OwnerNetId = link.Server.NetIdOf(e);
        link.Run(20);
        link.Server.World.Add(e, new Part500 { Value = 1 });
        link.Run(20);
        link.Server.World.Add(e, new Part350 { Value = 1 });
        link.Run(20);
        link.Server.World.Add(e, new Part200 { Value = 1 });
        link.Run(20);
        return e;
    }

    private static void SetParts(EntityWorld world, Entity e, int value)
    {
        world.Set(e, new Part500 { Value = value });
        world.Set(e, new Part350 { Value = value });
        world.Set(e, new Part200 { Value = value });
    }

    [Test]
    public void AnEntityAboveTheBudgetThatReturnsIsBroughtUpToDate()
    {
        foreach (bool despawnArrives in new[] { false, true })
        {
            string name = $"despawn arrives {despawnArrives}";
            var link = new ReplLink(Options(1100));
            Entity e = SpawnGrown(link, owned: false);
            link.AcksStopped = true;
            link.LossPercent = despawnArrives ? 0 : 100;
            link.Client.View.Position = new Double3(10000, 0, 0);
            link.Run(5);
            SetParts(link.Server.World, e, 2);
            link.Server.World.Remove<Hp>(e);
            link.Client.View.Position = new Double3(0, 0, 0);
            link.Settle();

            EntityWorld shown = link.Client.Mirror.World;
            Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(e), out Entity seen), name);
            Assert.Equal(2, shown.Get<Part500>(seen).Value, name);
            Assert.Equal(2, shown.Get<Part350>(seen).Value, name);
            Assert.Equal(2, shown.Get<Part200>(seen).Value, name);
            Assert.False(shown.Has<Hp>(seen), name + ": the removal is missing");
        }
    }

    [Test]
    public void ASplitOwnEntityDoesNotKeepABlockedOneOut()
    {
        // Without the position the own changes just fit one packet, with it they are split.
        foreach (int delay in new[] { 2, 6 })
        foreach (bool moves in new[] { false, true })
        {
            var link = new ReplLink(Options(1100)) { AckDelay = delay };
            Entity own = SpawnGrown(link, owned: true);
            Entity other = link.Server.Spawn(1, 0, 0, 0);
            link.Server.World.Add(other, new Part500 { Value = 0 });
            int oldest = 0;
            for (int tick = 1; tick <= 600; tick++)
            {
                if (tick % 4 == 0)
                {
                    SetParts(link.Server.World, own, tick);
                    if (moves) link.Server.World.Set(own, new Pos { Y = tick * 0.001 });
                }

                link.Server.World.Set(other, new Part500 { Value = tick });
                link.Tick();
                if (tick < 100) continue;
                EntityWorld shown = link.Client.Mirror.World;
                Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(other), out Entity seen));
                oldest = Math.Max(oldest, tick - shown.Get<Part500>(seen).Value);
            }

            Assert.True(oldest <= 40, $"delay {delay}, moves {moves}: a value is {oldest} ticks old");
        }
    }

    [Test]
    public void AnOwnEntityAboveTheBudgetIsReportedOnceAndStopsTheLastInput()
    {
        var link = new ReplLink(Options(1100));
        Entity own = SpawnGrown(link, owned: true);
        Assert.Equal(0L, link.Server.Replicator.OversizedEntities);
        ulong before = 0;
        for (int tick = 1; tick <= 50; tick++)
        {
            link.Client.View.LastInput = (ulong)tick;
            // With the position, the changes no longer fit one packet.
            link.Server.World.Set(own, new Pos { Y = tick });
            SetParts(link.Server.World, own, tick + 1);
            link.Tick();
            if (tick == 1) before = link.Client.Mirror.LastInput;
        }

        Assert.Equal(before, link.Client.Mirror.LastInput);
        Assert.Equal(1L, link.Server.Replicator.OversizedEntities);
        Assert.True(link.Server.Replicator.TryTakeOversized(out uint netId, out int bytes));
        Assert.Equal(link.Server.NetIdOf(own), netId);
        Assert.True(bytes > 1100 - 32, bytes + " bytes");
        Assert.False(link.Server.Replicator.TryTakeOversized(out _, out _));

        link.Settle();
        Assert.Equal(50UL, link.Client.Mirror.LastInput);
    }

    /// <summary>
    /// What is never sent: a whole own entity that is too large confirms no input, because the client has nothing that shows one. A
    /// single component that is too large does not hold up the number, or the player could never move.
    /// </summary>
    [Test]
    public void AnOwnEntityThatIsNeverSentConfirmsNoInput()
    {
        var link = new ReplLink(Options(1100));
        Entity own = link.Server.Spawn(0, 0, 0, 0);
        link.Client.View.OwnerNetId = link.Server.NetIdOf(own);
        link.Server.World.Add(own, new Big());
        link.Server.World.Add(own, new Part500());
        link.Server.World.Add(own, new Part350());
        for (int tick = 1; tick <= 20; tick++)
        {
            link.Client.View.LastInput = (ulong)tick;
            link.Tick();
            Assert.Equal(0UL, link.Client.Mirror.LastInput);
        }

        Assert.False(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(own), out _));
        Assert.Equal(1L, link.Server.Replicator.OversizedEntities);

        // It fits now, so it comes whole and the number goes on.
        link.Server.World.Remove<Part350>(own);
        link.Tick();
        Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(own), out _));
        Assert.Equal(20UL, link.Client.Mirror.LastInput);

        link.Server.World.Add(own, new Huge());
        for (int tick = 21; tick <= 60; tick++)
        {
            link.Client.View.LastInput = (ulong)tick;
            link.Server.World.Set(own, new Pos { Y = tick });
            link.Tick();
            Assert.Equal((ulong)tick, link.Client.Mirror.LastInput);
        }

        Assert.True(link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(own), out Entity mine));
        Assert.Equal(60.0, link.Client.Mirror.World.Get<Pos>(mine).Y);
        Assert.False(link.Client.Mirror.World.Has<Huge>(mine));
    }

    [Test]
    public void AnIdleStreamerTickAllocatesNothing()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        for (int x = -3; x <= 3; x++)
            for (int z = -3; z <= 3; z++)
                world.SetBlock(new Int3(x * 16 + 1, 12, z * 16 + 1), plank);
        world.SetBlock(new Int3(2, 13, 2), plank);
        var streamer = new ChunkStreamer(world, new ChunkStreamerOptions { ViewRadius = 3, UnloadRadius = 4, IsKnown = static _ => true });
        var sink = new ChunkCollectSink();
        for (int i = 0; i < 10; i++) streamer.Tick(new ChunkPos(0, 0), sink);
        Assert.Equal(49, sink.Messages.Count);

        Assert.True(world.TryGetChunkVersion(new ChunkPos(0, 0), out ulong version));
        Assert.Equal(ChunkMessages.VersionOf(world.CaptureChunk(new ChunkPos(0, 0))!), version);

        using NoGcScope noGc = NoGcScope.Enter();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int sent = 0;
        for (int i = 0; i < 100; i++) sent += streamer.Tick(new ChunkPos(0, 0), sink);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, sent);
        Assert.Equal(0L, allocated);
    }

    [Test]
    public void AcknowledgingASnapshotDoesNotAllocate()
    {
        using var rig = new SessionAckRig(0.0, 3);
        for (int i = 0; i < 300; i++) rig.Step();
        Assert.True(rig.Client.IsReady);
        long allocated = 0;
        for (int i = 0; i < 200; i++)
        {
            rig.Step();
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool sent = rig.Client.SendAck(1, 3);
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(sent);
            if (i >= 100) allocated += after - before;
        }

        Assert.Equal(0L, allocated, "allocated bytes over 100 acknowledgements");
    }
}
