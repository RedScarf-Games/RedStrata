using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Replication;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>An entity with a NetId and no replicated components is spawned, kept alive, and despawned explicitly or by leaving interest.</summary>
public sealed class ReplEmptyEntityTests
{
    [Test]
    public void EmptyEntityStaysAliveAcrossUpdatesAndDespawnsOnDestroy()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        Entity empty = server.World.Create();
        server.Replicator.AssignNetId(empty);
        uint netId = server.NetIdOf(empty);
        Entity busy = server.Spawn(5.0, 0.0, 0.0, 10);

        for (int i = 0; i < 5; i++)
        {
            server.World.Set(busy, new Hp { Value = 100 + i });
            server.Replicator.Tick();
            (long _, byte[] bytes) = server.Frame(client.View);
            Assert.Equal(ReplicationApplyResult.Applied, client.Receive(bytes));
            Assert.True(client.Mirror.TryGetEntity(netId, out Entity mirrored), "empty entity alive at tick " + i);
            Assert.False(client.Mirror.World.Has<Hp>(mirrored), "no components at tick " + i);
        }

        server.World.Destroy(empty);
        server.Replicator.Tick();
        (long _, byte[] despawn) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(despawn));
        Assert.False(client.Mirror.TryGetEntity(netId, out Entity _), "despawned");
    }

    [Test]
    public void EmptyEntityDespawnsWhenLeavingInterest()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 10.0, NearestK = 10, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        Entity empty = server.World.Create();
        server.Replicator.AssignNetId(empty);
        uint netId = server.NetIdOf(empty);

        server.Replicator.Tick();
        (long _, byte[] inside) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(inside));
        Assert.True(client.Mirror.TryGetEntity(netId, out Entity _), "in interest");

        client.View.Position = new Double3(1000.0, 0.0, 0.0);
        server.Replicator.Tick();
        (long _, byte[] outside) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(outside));
        Assert.False(client.Mirror.TryGetEntity(netId, out Entity _), "left interest");
    }
}
