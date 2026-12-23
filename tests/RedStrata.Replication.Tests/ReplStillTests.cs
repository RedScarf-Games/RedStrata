using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Many entities that do not change, such as the houses of a village.</summary>
public sealed class ReplStillTests
{
    /// <summary>
    /// More entities than fit one packet, and acknowledgements that take six ticks: each one appears once and stays, and after that
    /// they cost nothing.
    /// </summary>
    [Test]
    public void StillEntitiesAreSentOnceAndCostNothingAfterwards()
    {
        const int Count = 200, Delay = 6;
        var server = new ReplServer(new ReplicationOptions { NearestK = 256, InterestRadius = 500, ByteBudget = 1100 });
        var client = new ReplClient(server.Registry);
        client.View.Position = new Double3(3, 0, 5);
        for (int i = 0; i < Count; i++) server.Spawn(i % 20 * 10, 0, i / 20 * 10, i);

        var acks = new Queue<long>();
        int shown = 0, gone = 0, last = 0, ticks = 0;
        var seen = new HashSet<uint>();
        for (int tick = 0; tick < 200; tick++)
        {
            server.Replicator.Tick();
            (long _, byte[] bytes) = server.Frame(client.View);
            Assert.True(bytes.Length <= 1100, bytes.Length + " bytes");
            Assert.Equal(ReplicationApplyResult.Applied, client.Mirror.Apply(bytes));
            acks.Enqueue(client.Mirror.LastApplied);
            if (acks.Count > Delay) client.View.Acknowledge(acks.Dequeue());

            shown = 0;
            var now = new HashSet<uint>();
            foreach (var row in client.Mirror.World.Query().With<NetId>().Build().Each<NetId>()) now.Add(row.C1.Value);
            foreach (uint id in seen) gone += now.Contains(id) ? 0 : 1;
            seen = now;
            shown = now.Count;
            if (shown < Count) ticks = tick;
            last = bytes.Length;
        }

        Assert.Equal((Count, 0), (shown, gone));
        Assert.True(ticks < 60, "all are there after " + ticks + " ticks");
        Assert.True(last <= 16, last + " bytes for a snapshot without a change");
        Assert.Equal(Count, client.View.Priority.Count);
        client.View.Position = new Double3(5000, 0, 0);
        server.Frame(client.View);
        Assert.Equal(0, client.View.Priority.Count, "keeps a priority for each entity it ever saw");
    }

    /// <summary>While a village comes into sight, what moves in it still moves.</summary>
    [Test]
    public void NewEntitiesLeaveRoomForThoseThatMove()
    {
        var server = new ReplServer(new ReplicationOptions { NearestK = 256, InterestRadius = 500, ByteBudget = 1100 });
        var client = new ReplClient(server.Registry);
        var movers = new Entity[8];
        for (int i = 0; i < movers.Length; i++) movers[i] = server.Spawn(i, 0, 0, 0);
        var acks = new Queue<long>();
        int oldest = 0;
        for (int tick = 1; tick < 150; tick++)
        {
            for (int i = 0; tick == 20 && i < 200; i++) server.Spawn(20 + (i % 20 * 10), 0, i / 20 * 10, -1);
            foreach (Entity mover in movers) server.World.Set(mover, new Hp { Value = tick });
            server.Replicator.Tick();
            client.Mirror.Apply(server.Frame(client.View).Bytes);
            acks.Enqueue(client.Mirror.LastApplied);
            if (acks.Count > 6) client.View.Acknowledge(acks.Dequeue());
            if (tick < 20) continue;
            foreach (Entity mover in movers)
            {
                Assert.True(client.Mirror.TryGetEntity(server.NetIdOf(mover), out Entity e));
                oldest = Math.Max(oldest, tick - client.Mirror.World.Get<Hp>(e).Value);
            }
        }

        Assert.Equal(208, client.Mirror.World.EntityCount);
        Assert.True(oldest <= 1, "a mover is " + oldest + " ticks old");
    }
}
