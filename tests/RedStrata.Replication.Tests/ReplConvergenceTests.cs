using System.Collections.Generic;
using RedStrata.Entities;
using RedStrata.Replication;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Long-running convergence scenarios over a lossy simulated link.</summary>
public sealed class ReplConvergenceTests
{
    [Test(Category = "slow")]
    public void SpawnDeltaDespawnConvergesUnderPacketLoss()
    {
        ReplicationOptions options = new ReplicationOptions { InterestRadius = 1e6, NearestK = 200, ByteBudget = 4000 };
        ReplServer server = new ReplServer(options);
        ReplClient client = new ReplClient(server.Registry);
        List<Entity> alive = new List<Entity>();
        ulong rng = 12345UL;

        for (int tick = 0; tick < 200; tick++)
        {
            if (tick < 100)
            {
                alive.Add(server.Spawn(tick * 1.0, 0.0, 0.0, 100));
            }
            if (tick >= 100 && tick < 150 && (tick - 100) % 5 == 0 && alive.Count > 0)
            {
                Entity doomed = alive[0];
                alive.RemoveAt(0);
                server.World.Destroy(doomed);
            }
            if (alive.Count > 0)
            {
                Entity target = alive[(int)(ReplRng.Next(ref rng) % (ulong)alive.Count)];
                server.World.Set(target, new Hp { Value = (int)(ReplRng.Next(ref rng) % 1000UL) });
            }

            server.Replicator.Tick();
            (long _, byte[] bytes) = server.Frame(client.View);
            bool dropPacket = ReplRng.Next(ref rng) % 5UL == 0UL;
            bool dropAck = ReplRng.Next(ref rng) % 5UL == 0UL;
            if (!dropPacket)
            {
                client.Mirror.Apply(bytes);
                if (!dropAck)
                {
                    client.View.Acknowledge(client.Mirror.LastApplied);
                }
            }
        }

        for (int tick = 0; tick < 30; tick++)
        {
            server.Replicator.Tick();
            (long _, byte[] bytes) = server.Frame(client.View);
            client.Receive(bytes);
        }

        AssertConverged(server, client, alive);
    }

    /// <summary>Checks that the mirror holds exactly the alive entities with matching components.</summary>
    private static void AssertConverged(ReplServer server, ReplClient client, List<Entity> alive)
    {
        Assert.Equal(alive.Count, client.Mirror.World.EntityCount);
        for (int i = 0; i < alive.Count; i++)
        {
            Entity source = alive[i];
            uint netId = server.NetIdOf(source);
            Assert.True(client.Mirror.TryGetEntity(netId, out Entity mirrored), "missing entity " + netId);
            Assert.Equal(server.World.Get<Hp>(source).Value, client.Mirror.World.Get<Hp>(mirrored).Value);
            Pos p = server.World.Get<Pos>(source);
            Pos q = client.Mirror.World.Get<Pos>(mirrored);
            Assert.Near(p.X, q.X, 1e-9);
            Assert.Near(p.Y, q.Y, 1e-9);
            Assert.Near(p.Z, q.Z, 1e-9);
        }
    }
}
