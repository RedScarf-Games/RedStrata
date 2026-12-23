using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Per-entity confirmation: what arrives under delay, loss and reordering.</summary>
public sealed class ReplConfirmTests
{
    private static ReplicationOptions Options(int budget = 1100) =>
        new() { NearestK = 256, InterestRadius = 500, ByteBudget = budget };

    /// <summary>The components of one tick do not fit one packet.</summary>
    [Test]
    public void MoversNeverGoBackAndConverge()
    {
        foreach (int count in new[] { 40, 64 })
        foreach (int delay in new[] { 3, 6, 40 })
        foreach (int loss in new[] { 0, 10 })
        foreach (bool reorder in new[] { false, true })
        {
            string name = $"{count} movers, delay {delay}, loss {loss}, reorder {reorder}";
            var link = new ReplLink(Options()) { AckDelay = delay, LossPercent = loss, Reorder = reorder };
            var movers = new Entity[count];
            var newest = new int[count];
            for (int i = 0; i < count; i++) movers[i] = link.Server.Spawn(i, 0, 0, 0);
            int worst = 0;
            for (int tick = 1; tick <= 200; tick++)
            {
                for (int i = 0; i < count; i++)
                {
                    link.Server.World.Set(movers[i], new Pos { X = i, Y = tick });
                    link.Server.World.Set(movers[i], new Hp { Value = tick });
                }

                link.Tick();
                for (int i = 0; i < count; i++)
                {
                    if (!link.Client.Mirror.TryGetEntity(link.Server.NetIdOf(movers[i]), out Entity e)) continue;
                    int hp = link.Client.Mirror.World.Get<Hp>(e).Value;
                    Assert.True(hp >= newest[i], $"{name}: {newest[i]} went back to {hp}");
                    double y = link.Client.Mirror.World.Get<Pos>(e).Y;
                    Assert.True(y == hp, $"{name}: {hp} and position {y} are of two ticks");
                    newest[i] = hp;
                    if (tick > 100) worst = Math.Max(worst, tick - hp);
                }
            }

            if (loss == 0 && !reorder) Assert.True(worst <= delay / 2 + 12, $"{name}: a value is {worst} ticks old");
            link.Settle();
            AssertSame(link, name);
        }
    }

    [Test]
    public void ValueThatReturnsConvergesWhateverPacketIsLost()
    {
        foreach (int delay in new[] { 0, 3, 8 })
        foreach (int back in new[] { 1, 2, 5 })
        for (int lost = 0; lost < 16; lost++)
        {
            string name = $"delay {delay}, back after {back}, lost {lost}";
            var link = new ReplLink(Options()) { AckDelay = delay };
            Entity e = link.Server.Spawn(0, 0, 0, 1);
            link.Run(20);
            link.Lost.Add(link.Sent + lost);
            link.Server.World.Set(e, new Hp { Value = 2 });
            link.Run(back);
            link.Server.World.Set(e, new Hp { Value = 1 });
            link.Run(40);
            Assert.True(link.LastLength <= 16, name);
            AssertSame(link, name);
        }
    }

    [Test]
    public void StillEntitiesAllArriveWhateverTheAckDelay()
    {
        const int Count = 200;
        foreach (int delay in new[] { 6, 31, 40, 200 })
        {
            var link = new ReplLink(Options()) { AckDelay = delay };
            for (int i = 0; i < Count; i++) link.Server.Spawn(i % 20 * 10, 0, i / 20 * 10, i);
            int most = 0;
            for (int tick = 0; tick < 100 + 3 * delay; tick++)
            {
                link.Tick();
                int held = link.Client.Mirror.World.EntityCount;
                Assert.True(held >= most, $"delay {delay}: an entity vanished");
                most = held;
            }

            Assert.Equal(Count, most);
            Assert.True(link.LastLength <= 16, $"delay {delay}: {link.LastLength} bytes without a change");
            AssertSame(link, "delay " + delay);
        }
    }

    [Test]
    public void LongGapWithoutAcksDestroysNothing()
    {
        var link = new ReplLink(Options()) { AckDelay = 4 };
        var entities = new List<Entity>();
        for (int i = 0; i < 100; i++) entities.Add(link.Server.Spawn(i, 0, 0, i));
        link.Run(40);
        Assert.Equal(100, link.Client.Mirror.World.EntityCount);

        link.AcksStopped = true;
        for (int tick = 0; tick < 100; tick++)
        {
            link.Server.World.Set(entities[tick], new Hp { Value = 1000 + tick });
            link.Tick();
            Assert.Equal(100, link.Client.Mirror.World.EntityCount);
        }

        link.Settle();
        AssertSame(link, "after the gap");
    }

    [Test]
    public void EntityThatLeavesAndReturnsConvergesUnderLoss()
    {
        foreach (int delay in new[] { 0, 6 })
        foreach (int away in new[] { 1, 3, 10 })
        for (int lost = 0; lost < 20; lost++)
        {
            string name = $"delay {delay}, away {away}, lost from {lost}";
            var link = new ReplLink(Options()) { AckDelay = delay };
            Entity e = link.Server.Spawn(0, 0, 0, 1);
            link.Server.World.Add(e, new Big { Value = 3 });
            link.Run(20);
            for (int i = 0; i < 6; i++) link.Lost.Add(link.Sent + lost + i);
            link.Server.World.Set(e, new Pos { X = 5000 });
            link.Run(away);
            link.Server.World.Set(e, new Pos { X = 1 });
            link.Server.World.Remove<Big>(e);
            link.Server.World.Set(e, new Hp { Value = 2 });
            link.Run(60);
            AssertSame(link, name);
        }
    }

    [Test]
    public void ComponentAddedAndRemovedConvergesUnderLoss()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var link = new ReplLink(Options(), seed) { AckDelay = 5, LossPercent = 30, Reorder = true };
            Entity e = link.Server.Spawn(0, 0, 0, 1);
            for (int tick = 0; tick < 100; tick++)
            {
                if (link.Roll(4) == 0)
                {
                    if (link.Server.World.Has<Big>(e)) link.Server.World.Remove<Big>(e);
                    else link.Server.World.Add(e, new Big { Value = tick });
                }

                link.Tick();
            }

            link.Settle();
            AssertSame(link, "seed " + seed);
        }
    }

    [Test]
    public void OversizedEntityIsCountedAndBlocksNoOther()
    {
        var link = new ReplLink(Options(256));
        Entity big = link.Server.Spawn(0, 0, 0, 1);
        link.Server.World.Add(big, new Big());
        Entity huge = link.Server.Spawn(1, 0, 0, 2);
        link.Server.World.Add(huge, new Huge());
        for (int i = 0; i < 20; i++) link.Server.Spawn(2 + i, 0, 0, i);
        link.Run(30);

        Assert.Equal(20, link.Client.Mirror.World.EntityCount);
        Assert.Equal(2L, link.Server.Replicator.OversizedEntities);
        var reported = new List<uint>();
        while (link.Server.Replicator.TryTakeOversized(out uint netId, out int bytes))
        {
            Assert.True(bytes > 256 - 32, bytes + " bytes");
            reported.Add(netId);
        }

        reported.Sort();
        Assert.SequenceEqual(new[] { link.Server.NetIdOf(big), link.Server.NetIdOf(huge) }, reported.ToArray());
        link.Run(5);
        Assert.False(link.Server.Replicator.TryTakeOversized(out _, out _), "reported twice");
        link.Server.World.Destroy(big);
        link.Run(5);
        Assert.Equal(2L, link.Server.Replicator.OversizedEntities);
    }

    [Test]
    public void HostileAcksConfirmNothingThatWasNotSent()
    {
        var link = new ReplLink(Options()) { AcksStopped = true };
        ClientView view = link.Client.View;
        link.Server.Spawn(0, 0, 0, 1);
        view.Acknowledge(1, uint.MaxValue);
        link.Run(3);
        view.Acknowledge(4, uint.MaxValue);
        view.Acknowledge(long.MaxValue, uint.MaxValue);
        view.Acknowledge(0, uint.MaxValue);
        view.Acknowledge(-7, uint.MaxValue);
        Assert.Equal(0L, view.LastAcknowledged);
        link.Run(1);
        Assert.True(link.LastLength > 16, "the unconfirmed entity is no longer sent");

        for (int i = 0; i < 3; i++) view.Acknowledge(4, uint.MaxValue);
        view.Acknowledge(1, uint.MaxValue);
        Assert.Equal(4L, view.LastAcknowledged);
        link.Run(1);
        Assert.True(link.LastLength <= 16, link.LastLength + " bytes");
    }

    [Test]
    public void TheMirrorNamesTheSnapshotsBeforeTheNewest()
    {
        var link = new ReplLink(Options()) { AcksStopped = true };
        link.Lost.Add(1);
        link.Lost.Add(2);
        link.Run(5);
        Assert.Equal((5L, 0b1001u), (link.Client.Mirror.LastApplied, link.Client.Mirror.AppliedBefore));
        for (int i = 5; i < 36; i++) link.Lost.Add(i);
        link.Run(32);
        Assert.Equal((37L, 0x8000_0000u), (link.Client.Mirror.LastApplied, link.Client.Mirror.AppliedBefore));
        for (int i = 37; i < 70; i++) link.Lost.Add(i);
        link.Run(34);
        Assert.Equal((71L, 0u), (link.Client.Mirror.LastApplied, link.Client.Mirror.AppliedBefore));
    }

    [Test]
    public void CorruptPacketsThrowOrLeaveAMirrorThatIsUnchanged()
    {
        var server = new ReplServer(Options());
        var view = new ClientView();
        for (int i = 0; i < 5; i++) server.Spawn(i, 0, 0, i);
        server.Replicator.Tick();
        byte[] first = server.Frame(view).Bytes;
        byte[] second = server.Frame(view).Bytes;
        ulong rng = 7;
        for (int round = 0; round < 3000; round++)
        {
            var mirror = new EntityMirror(server.Registry, new EntityWorld());
            Assert.Equal(ReplicationApplyResult.Applied, mirror.Apply(first));
            byte[] bad = (byte[])second.Clone();
            for (int i = 0; i <= round % 3; i++) bad[ReplRng.Next(ref rng) % (ulong)bad.Length] = (byte)ReplRng.Next(ref rng);
            try
            {
                mirror.Apply(bad);
            }
            catch (WireFormatException)
            {
                Assert.Equal(1L, mirror.LastApplied);
                Assert.Equal(5, mirror.World.EntityCount);
                Assert.Equal(ReplicationApplyResult.Applied, mirror.Apply(second));
            }
        }
    }

    [Test]
    public void OnlyRecordsOfThePacketChangeTheMirror()
    {
        var server = new ReplServer(Options());
        var client = new ReplClient(server.Registry);
        Entity own = client.Mirror.World.Create();
        client.Mirror.World.Add(own, new NetId { Value = 900 });
        using var w = new ByteWriter();
        w.WriteU64(1);
        w.WriteVarU64(0);
        w.WriteU8(255);
        w.WriteU8(1);
        w.WriteVarU64(0);
        w.WriteVarU32(1);
        w.WriteVarU32(900);
        w.WriteU8(1); // despawn of an entity that the mirror never got
        Assert.Equal(ReplicationApplyResult.Applied, client.Mirror.Apply(w.ToArray()));
        Assert.True(client.Mirror.World.IsAlive(own), "destroyed an entity of the client");
    }

    [Test]
    public void ALateUpdateOfADespawnedEntityIsStale()
    {
        var server = new ReplServer(Options());
        var client = new ReplClient(server.Registry);
        Entity e = server.Spawn(0, 0, 0, 1);
        server.Replicator.Tick();
        client.Receive(server.Frame(client.View).Bytes);
        server.World.Set(e, new Hp { Value = 2 });
        byte[] late = server.Frame(client.View).Bytes;
        server.World.Destroy(e);
        server.Replicator.Tick();
        client.Receive(server.Frame(client.View).Bytes);

        Assert.Equal(ReplicationApplyResult.Stale, client.Mirror.Apply(late));
        Assert.Equal(0, client.Mirror.World.EntityCount);
    }

    [Test]
    public void ClientThatConfirmsNoDespawnIsGivenUp()
    {
        var link = new ReplLink(Options(65536)) { AcksStopped = true };
        var alive = new List<Entity>();
        for (int round = 0; round < 40 && !link.Client.View.Unresponsive; round++)
        {
            foreach (Entity e in alive) link.Server.World.Destroy(e);
            alive.Clear();
            for (int i = 0; i < 250; i++) alive.Add(link.Server.Spawn(i, 0, 0, i));
            link.Run(1);
        }

        Assert.True(link.Client.View.Unresponsive);
        Assert.Equal(18, link.Sent, "at " + ClientView.MaxPendingDespawns + " pending");
        Assert.Equal(0, link.LastLength);
    }

    /// <summary>Random spawns, changes, moves and owner changes; after quiet ticks the mirror equals what the client may see.</summary>
    [Test]
    public void RandomWorldConverges()
    {
        for (ulong seed = 1; seed <= 25; seed++)
        {
            var link = new ReplLink(new ReplicationOptions { NearestK = 256, InterestRadius = 50, ByteBudget = 700 }, seed)
            {
                AckDelay = (int)(seed % 5) * 9,
                LossPercent = (int)(seed % 4) * 10,
                Reorder = seed % 2 == 0,
            };
            var alive = new List<Entity>();
            for (int tick = 0; tick < 150; tick++)
            {
                Change(link, alive, tick);
                link.Tick();
            }

            link.Settle();
            AssertSame(link, "seed " + seed);
        }
    }

    private static void Change(ReplLink link, List<Entity> alive, int tick)
    {
        EntityWorld world = link.Server.World;
        for (int step = 0; step < 6; step++)
        {
            int what = link.Roll(8);
            if (what == 0 || alive.Count < 10)
            {
                alive.Add(link.Server.Spawn(link.Roll(100) - 50, 0, link.Roll(20), tick));
                continue;
            }

            int i = link.Roll(alive.Count);
            Entity e = alive[i];
            switch (what)
            {
                case 1:
                    world.Destroy(e);
                    alive.RemoveAt(i);
                    break;
                case 2:
                    world.Set(e, new Pos { X = link.Roll(160) - 80, Z = link.Roll(20) });
                    break;
                case 3:
                    world.Set(e, new Hp { Value = link.Roll(3) });
                    break;
                case 4:
                    if (world.Has<Big>(e)) world.Remove<Big>(e);
                    else world.Add(e, new Big { Value = tick });
                    break;
                case 5:
                    if (world.Has<Inventory>(e)) world.Remove<Inventory>(e);
                    else world.Add(e, new Inventory { Value = tick });
                    break;
                case 6:
                    link.Client.View.OwnerNetId = link.Server.NetIdOf(e);
                    break;
            }
        }
    }

    private static List<(uint NetId, Pos Pos, Hp Hp)> Rows(ReplServer server)
    {
        var rows = new List<(uint, Pos, Hp)>();
        foreach (var row in server.World.Query().With<NetId>().Build().Each<NetId>())
            rows.Add((row.C1.Value, server.World.Get<Pos>(row.Entity), server.World.Get<Hp>(row.Entity)));
        return rows;
    }

    /// <summary>The mirror holds exactly the entities within reach of the client, with the components it may see.</summary>
    private static void AssertSame(ReplLink link, string name)
    {
        ReplServer server = link.Server;
        ClientView view = link.Client.View;
        EntityMirror mirror = link.Client.Mirror;
        int expected = 0;
        foreach ((uint netId, Pos pos, Hp hp) in Rows(server))
        {
            double dx = pos.X - view.Position.X, dy = pos.Y - view.Position.Y, dz = pos.Z - view.Position.Z;
            double radius = link.Radius;
            bool owner = netId == view.OwnerNetId;
            if (!owner && dx * dx + dy * dy + dz * dz > radius * radius) continue;
            expected++;
            Assert.True(server.World.TryGetByNetId(netId, out Entity source));
            Assert.True(mirror.TryGetEntity(netId, out Entity e), $"{name}: entity {netId} is missing");
            Assert.Equal(hp.Value, mirror.World.Get<Hp>(e).Value, $"{name}: hp of {netId}");
            Assert.Equal((pos.X, pos.Y, pos.Z), (mirror.World.Get<Pos>(e).X, mirror.World.Get<Pos>(e).Y, mirror.World.Get<Pos>(e).Z), name);
            Assert.Equal(server.World.Has<Big>(source), mirror.World.Has<Big>(e), $"{name}: big of {netId}");
            Assert.Equal(owner && server.World.Has<Inventory>(source), mirror.World.Has<Inventory>(e), $"{name}: inventory of {netId}");
        }

        Assert.Equal(expected, mirror.World.EntityCount, name);
    }
}
