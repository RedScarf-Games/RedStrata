using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Replication;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Removing a replicated component on the server removes it on the client, even when packets are lost.</summary>
public sealed class ReplRemoveComponentTests
{
    [Test]
    public void RemovedComponentIsRemovedOnClientAfterDroppedPacket()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        Entity e = server.Spawn(1.0, 2.0, 3.0, 50);
        uint netId = server.NetIdOf(e);

        server.Replicator.Tick();
        (long _, byte[] first) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(first));
        Assert.True(client.Mirror.TryGetEntity(netId, out Entity mirrored), "spawn");
        Assert.True(client.Mirror.World.Has<Hp>(mirrored), "hp before removal");

        server.World.Remove<Hp>(e);
        server.Replicator.Tick();
        (long _, byte[] lost) = server.Frame(client.View);
        Assert.True(lost.Length > 0, "removal frame");

        // The removal frame is never applied or acknowledged, so the next delta is based on the older snapshot.
        server.World.Set(e, new Pos { X = 9.0, Y = 2.0, Z = 3.0 });
        server.Replicator.Tick();
        (long _, byte[] later) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(later));
        Assert.True(client.Mirror.TryGetEntity(netId, out mirrored), "entity after removal");
        Assert.False(client.Mirror.World.Has<Hp>(mirrored), "hp after removal");
        Assert.Near(9.0, client.Mirror.World.Get<Pos>(mirrored).X, 1e-9);
    }

    [Test]
    public void TruncatedRemovalFrameThrowsAndLeavesMirrorUnchanged()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        Entity e = server.Spawn(1.0, 2.0, 3.0, 50);
        uint netId = server.NetIdOf(e);

        server.Replicator.Tick();
        (long _, byte[] first) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(first));

        server.World.Remove<Hp>(e);
        server.Replicator.Tick();
        (long _, byte[] removal) = server.Frame(client.View);
        Assert.True(client.Mirror.TryGetEntity(netId, out Entity mirrored), "spawn");

        for (int cut = 0; cut < removal.Length; cut++)
        {
            byte[] prefix = removal[..cut];
            Assert.Throws<WireFormatException>(() => client.Mirror.Apply(prefix), "offset " + cut);
            Assert.True(client.Mirror.World.Has<Hp>(mirrored), "hp unchanged at offset " + cut);
            Assert.Equal(1L, client.Mirror.LastApplied);
        }

        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(removal));
        Assert.False(client.Mirror.World.Has<Hp>(mirrored), "hp after valid removal");
    }
}
