using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Replication;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Delta encoding, interest, priority, owner-only, retransmit and budget behaviour.</summary>
public sealed class ReplDeltaTests
{
    [Test]
    public void SmallDeltaWhenOneComponentChanges()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 100, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        Entity[] entities = new Entity[50];
        for (int i = 0; i < entities.Length; i++)
        {
            entities[i] = server.Spawn(i + 1.0, 0.0, 0.0, 100);
        }

        server.Replicator.Tick();
        (long _, byte[] full) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(full));
        Assert.True(full.Length > 500, "full packet too small: " + full.Length);

        server.World.Set(entities[7], new Hp { Value = 555 });
        server.Replicator.Tick();
        (long _, byte[] delta) = server.Frame(client.View);
        Assert.True(delta.Length < 40, "delta too large: " + delta.Length);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(delta));
        Assert.Equal(50, client.Mirror.World.EntityCount);
    }

    [Test]
    public void InterestRadiusAndNearestKSelectClosestEntities()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 10.0, NearestK = 3, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        uint[] netIds = new uint[20];
        for (int i = 0; i < netIds.Length; i++)
        {
            netIds[i] = server.NetIdOf(server.Spawn(i + 1.0, 0.0, 0.0, 10));
        }

        client.View.Position = new Double3(0.0, 0.0, 0.0);
        server.Replicator.Tick();
        (long _, byte[] bytes) = server.Frame(client.View);
        client.Receive(bytes);

        Assert.Equal(3, client.Mirror.World.EntityCount);
        for (int i = 0; i < netIds.Length; i++)
        {
            bool expected = i < 3;
            Assert.Equal(expected, client.Mirror.TryGetEntity(netIds[i], out Entity _));
        }
    }

    [Test]
    public void PriorityLimitsFirstPacketThenSendsAll()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 8, ByteBudget = 256 });
        ReplClient client = new ReplClient(server.Registry);
        uint[] netIds = new uint[20];
        for (int i = 0; i < netIds.Length; i++)
        {
            netIds[i] = server.NetIdOf(server.Spawn(i + 1.0, 0.0, 0.0, 10));
        }

        server.Replicator.Tick();
        (long _, byte[] first) = server.Frame(client.View);
        client.Receive(first);
        Assert.True(client.Mirror.World.EntityCount < 8, "first packet sent too many: " + client.Mirror.World.EntityCount);
        Assert.True(client.Mirror.TryGetEntity(netIds[0], out Entity _), "nearest entity missing from first packet");

        for (int tick = 0; tick < 20; tick++)
        {
            server.Replicator.Tick();
            (long _, byte[] bytes) = server.Frame(client.View);
            client.Receive(bytes);
        }

        Assert.Equal(8, client.Mirror.World.EntityCount);
    }

    [Test]
    public void OwnerOnlyComponentReachesOnlyOwner()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        ReplClient owner = new ReplClient(server.Registry);
        ReplClient other = new ReplClient(server.Registry);
        Entity ownerEntity = server.Spawn(1.0, 0.0, 0.0, 10);
        Entity otherEntity = server.Spawn(2.0, 0.0, 0.0, 10);
        server.World.Add(ownerEntity, new Inventory { Value = 7 });
        server.World.Add(otherEntity, new Inventory { Value = 9 });
        uint ownerNetId = server.NetIdOf(ownerEntity);
        owner.View.OwnerNetId = ownerNetId;
        other.View.OwnerNetId = 0;

        server.Replicator.Tick();
        (long _, byte[] ownerBytes) = server.Frame(owner.View);
        (long _, byte[] otherBytes) = server.Frame(other.View);
        owner.Receive(ownerBytes);
        other.Receive(otherBytes);

        Assert.True(owner.Mirror.TryGetEntity(ownerNetId, out Entity mine), "owner entity missing");
        Assert.True(owner.Mirror.World.Has<Inventory>(mine), "owner lost its inventory");
        Assert.Equal(7, owner.Mirror.World.Get<Inventory>(mine).Value);

        Assert.True(other.Mirror.TryGetEntity(ownerNetId, out Entity theirs), "entity missing for other client");
        Assert.False(other.Mirror.World.Has<Inventory>(theirs));
        Assert.Equal(10, other.Mirror.World.Get<Hp>(theirs).Value);
    }

    [Test]
    public void UnackedUpdateIsSentAgain()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        ReplClient client = new ReplClient(server.Registry);
        Entity e = server.Spawn(1.0, 0.0, 0.0, 10);

        server.Replicator.Tick();
        (long _, byte[] p1) = server.Frame(client.View);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(p1));

        server.World.Set(e, new Hp { Value = 20 });
        server.Replicator.Tick();
        (long _, byte[] _) = server.Frame(client.View);

        server.World.Set(e, new Hp { Value = 30 });
        server.Replicator.Tick();
        (long id3, byte[] p3) = server.Frame(client.View);
        Assert.Equal(id3, (long)new ByteReader(p3).ReadU64());

        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(p3));
        Assert.True(client.Mirror.TryGetEntity(server.NetIdOf(e), out Entity mirrored), "entity missing after retransmit");
        Assert.Equal(30, client.Mirror.World.Get<Hp>(mirrored).Value);
    }

    [Test]
    public void ByteBudgetIsRespected()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 100, ByteBudget = 300 });
        ReplClient client = new ReplClient(server.Registry);
        for (int i = 0; i < 100; i++)
        {
            server.Spawn(i + 1.0, 0.0, 0.0, 10);
        }

        for (int tick = 0; tick < 5; tick++)
        {
            server.Replicator.Tick();
            (long _, byte[] bytes) = server.Frame(client.View);
            Assert.True(bytes.Length <= 300, "packet over budget: " + bytes.Length);
            client.Receive(bytes);
        }
    }
}
