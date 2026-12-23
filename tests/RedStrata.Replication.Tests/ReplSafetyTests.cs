using System;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Replication;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Malformed input must throw WireFormatException and leave the mirror unchanged.</summary>
public sealed class ReplSafetyTests
{
    [Test]
    public void TruncationAtEveryOffsetThrowsAndLeavesMirrorUnchanged()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        for (int i = 0; i < 5; i++)
        {
            server.Spawn(i + 1.0, 2.0, 3.0, 40 + i);
        }

        server.Replicator.Tick();
        (long _, byte[] full) = server.Frame(new ClientView());

        for (int cut = 0; cut < full.Length; cut++)
        {
            ReplClient client = new ReplClient(server.Registry);
            byte[] prefix = full[..cut];
            Assert.Throws<WireFormatException>(() => client.Mirror.Apply(prefix.AsSpan()), "offset " + cut);
            Assert.Equal(0, client.Mirror.World.EntityCount);
            Assert.Equal(0L, client.Mirror.LastApplied);
        }

        ReplClient good = new ReplClient(server.Registry);
        Assert.Equal(ReplicationApplyResult.Applied, good.Receive(full));
        Assert.Equal(5, good.Mirror.World.EntityCount);
    }

    [Test]
    public void MalformedPacketsThrowAndLeaveMirrorUnchanged()
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 4000 });
        server.Spawn(1.0, 0.0, 0.0, 10);
        server.Replicator.Tick();
        (long _, byte[] valid) = server.Frame(new ClientView());

        byte[] badCodec = Upsert(1, 1, 1, 200, 1, new byte[8]);
        byte[] badVersion = Upsert(1, 1, 1, 0, 999, new byte[8]);
        byte[] hugeEntities = Upsert(1000000, 1, 0, 0, 0, new byte[0]);
        byte[] hugeComponents = Upsert(1, 1, 1000, 0, 0, new byte[0]);

        ExpectRejected(server, badCodec);
        ExpectRejected(server, badVersion);
        ExpectRejected(server, hugeEntities);
        ExpectRejected(server, hugeComponents);

        ReplClient client = new ReplClient(server.Registry);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(valid));
        Assert.Equal(1, client.Mirror.World.EntityCount);
    }

    /// <summary>The number of the last input comes with the state that shows it: not with a late packet, nor with a broken one.</summary>
    [Test]
    public void TheLastInputComesWithItsSnapshot()
    {
        var server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10, ByteBudget = 256 });
        server.Spawn(1, 2, 3, 40);
        server.Replicator.Tick();
        var client = new ReplClient(server.Registry);
        (_, byte[] none) = server.Frame(client.View);
        client.Receive(none);
        Assert.Equal((0UL, (int?)null), (client.Mirror.LastInput, client.Mirror.InputsWaiting));

        client.View.LastInput = 7;
        (_, byte[] late) = server.Frame(client.View);
        client.View.LastInput = ulong.MaxValue;
        client.View.InputsWaiting = -3;
        (_, byte[] next) = server.Frame(client.View);
        Assert.True(next.Length <= 256);
        byte[] broken = [.. next, 0];
        Assert.Throws<WireFormatException>(() => client.Mirror.Apply(broken));
        Assert.Equal(0UL, client.Mirror.LastInput);
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(next));
        Assert.Equal((ulong.MaxValue, (int?)-3), (client.Mirror.LastInput, client.Mirror.InputsWaiting));
        Assert.Equal(ReplicationApplyResult.Stale, client.Receive(late));
        Assert.Equal(ulong.MaxValue, client.Mirror.LastInput);
    }

    [Test]
    public void AnOwnStateFlagThatIsNeitherZeroNorOneIsMalformed()
    {
        var server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 10 });
        server.Spawn(1, 2, 3, 40);
        server.Replicator.Tick();
        var client = new ReplClient(server.Registry);
        client.View.LastInput = 7;
        (_, byte[] packet) = server.Frame(client.View);
        const int Flag = 8 + 1 + 1; // id, last input, waiting inputs
        Assert.Equal((byte)1, packet[Flag]);
        packet[Flag] = 2;
        Assert.Throws<WireFormatException>(() => client.Mirror.Apply(packet));
        Assert.Equal((0L, 0), (client.Mirror.LastApplied, client.Mirror.World.EntityCount));

        packet[Flag] = 0;
        Assert.Equal(ReplicationApplyResult.Applied, client.Receive(packet));
        Assert.Equal((1, 0UL), (client.Mirror.World.EntityCount, client.Mirror.LastInput));
    }

    /// <summary>LastInput belongs to the state of the own entity, so that is sent even when others wait longer and fill the packet.</summary>
    [Test]
    public void TheOwnEntityIsInEverySnapshot()
    {
        var server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 200, ByteBudget = 256 });
        uint own = 0;
        for (int i = 0; i < 200; i++)
        {
            Entity e = server.Spawn(i, 0, 0, 40);
            if (i == 150) own = server.World.Get<NetId>(e).Value;
        }

        var view = new ClientView { OwnerNetId = own };
        server.Replicator.Tick();
        for (int i = 0; i < 100; i++)
        {
            (_, byte[] packet) = server.Frame(view); // nothing is acknowledged, so each one stands for itself
            var client = new ReplClient(server.Registry);
            Assert.Equal(ReplicationApplyResult.Applied, client.Receive(packet));
            Assert.True(client.Mirror.TryGetEntity(own, out _), "own entity left out");
        }
    }

    /// <summary>A server cannot make the client keep ever more entities.</summary>
    [Test]
    public void TheMirrorHoldsNoMoreEntitiesThanAllowed()
    {
        var server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 20, ByteBudget = 65536 });
        for (int i = 0; i < 11; i++) server.Spawn(i, 0, 0, 40);
        server.Replicator.Tick();
        (_, byte[] packet) = server.Frame(new ReplClient(server.Registry).View);
        var mirror = new EntityMirror(server.Registry, new EntityWorld()) { MaxEntities = 10 };
        Assert.Throws<WireFormatException>(() => mirror.Apply(packet));
        Assert.Equal(0, mirror.World.EntityCount);
        Assert.Equal(ReplicationApplyResult.Applied, new EntityMirror(server.Registry, new EntityWorld()) { MaxEntities = 11 }.Apply(packet));
    }

    private static void ExpectRejected(ReplServer server, byte[] packet)
    {
        ReplClient client = new ReplClient(server.Registry);
        Assert.Throws<WireFormatException>(() => client.Mirror.Apply(packet.AsSpan()), "crafted packet");
        Assert.Equal(0, client.Mirror.World.EntityCount);
        Assert.Equal(0L, client.Mirror.LastApplied);
    }

    /// <summary>Builds a single-entity upsert packet with explicit header and component fields.</summary>
    private static byte[] Upsert(uint entityCount, uint netId, uint componentCount, byte codec, ushort version, byte[] blob)
    {
        using ByteWriter w = new ByteWriter(64);
        w.WriteU64(1UL);
        w.WriteVarU64(0UL);
        w.WriteU8(255);
        w.WriteU8(1);
        w.WriteVarU64(0UL);
        w.WriteVarU32(entityCount);
        w.WriteVarU32(netId);
        w.WriteU8(0);
        w.WriteVarU32(componentCount);
        w.WriteU8(codec);
        w.WriteU16(version);
        w.WriteVarU32((uint)blob.Length);
        w.WriteBytes(blob);
        return w.ToArray();
    }
}
