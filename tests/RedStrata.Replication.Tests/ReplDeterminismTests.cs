using System;
using System.Runtime.CompilerServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Replication;
using RedStrata.Testing;

namespace RedStrata.Replication.Tests;

/// <summary>Byte determinism and steady-state allocation of the replication path.</summary>
public sealed class ReplDeterminismTests
{
    [Test]
    public void IdenticalWorldsProduceIdenticalBytes()
    {
        byte[] a = BuildSeededPacket(12345UL);
        byte[] b = BuildSeededPacket(12345UL);
        Assert.SequenceEqual<byte>(a, b, "same seed must give same bytes");
    }

    [Test]
    public void SteadyStateReplicationDoesNotAllocate()
    {
        ReplicationOptions options = new ReplicationOptions { InterestRadius = 1e6, NearestK = 100, ByteBudget = 8000 };
        ReplServer server = new ReplServer(options);
        ReplClient client = new ReplClient(server.Registry);
        Entity[] entities = new Entity[100];
        for (int i = 0; i < entities.Length; i++)
        {
            entities[i] = server.Spawn(i * 1.5, 0.0, 0.0, i);
        }

        ClientView view = client.View;
        view.Position = new Double3(0.0, 0.0, 0.0);
        using ByteWriter writer = new ByteWriter(65536);

        using NoGcScope noGc = NoGcScope.Enter();
        for (int i = 0; i < 100; i++)
        {
            Step(server, client, view, writer, entities, i);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Step(server, client, view, writer, entities, i + 100);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated, "steady-state allocated bytes over 1000 updates");
    }

    /// <summary>
    /// The view goes back and forth, so entities appear and go every few ticks, and the number that the mirror holds crosses the
    /// size of a storage chunk each way. Once every list has its size this costs no memory.
    /// </summary>
    [Test]
    public static void AMirrorWithAMovingViewAllocatesNothing()
    {
        const int Period = 800;
        var server = new ReplServer(new ReplicationOptions { NearestK = 256, InterestRadius = 100.0 });
        var client = new ReplClient(server.Registry);
        for (int i = 0; i < 150; i++) server.World.Add(server.Spawn(i * 2, 0.0, 0.0, i), new Part200 { Value = i });
        using ByteWriter writer = new ByteWriter(65536);
        QueryView held = client.Mirror.World.Query().With<NetId>().Build();
        int perChunk = Chunk.TargetBytes / (Unsafe.SizeOf<Entity>() + Unsafe.SizeOf<Pos>() + Unsafe.SizeOf<Hp>()
            + Unsafe.SizeOf<NetId>() + Unsafe.SizeOf<Part200>());
        int least = int.MaxValue, most = 0, changes = 0, last = 0;

        using NoGcScope noGc = NoGcScope.Enter();
        long allocated = 0;
        for (int tick = 0; tick < 4 * Period; tick++)
        {
            int phase = tick % Period;
            client.View.Position = new Double3(Math.Min(phase, Period - phase) * 0.5, 0.0, 0.0);
            server.Replicator.Tick();
            writer.Reset();
            server.Replicator.Build(client.View, writer);
            long before = GC.GetAllocatedBytesForCurrentThread();
            ReplicationApplyResult result = client.Mirror.Apply(writer.WrittenSpan);
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(ReplicationApplyResult.Applied, result);
            client.View.Acknowledge(client.Mirror.LastApplied, client.Mirror.AppliedBefore);
            if (tick < 2 * Period) continue;

            allocated += after - before;
            int count = held.Count();
            changes += count != last ? 1 : 0;
            (least, most, last) = (Math.Min(least, count), Math.Max(most, count), count);
        }

        Assert.True(least < perChunk && most > perChunk, least + " to " + most + " entities, " + perChunk + " in a chunk");
        Assert.True(changes > Period / 4, changes + " changes of the count");
        Assert.Equal(0L, allocated, "allocated bytes of the mirror over two rounds");
    }

    private static void Step(ReplServer server, ReplClient client, ClientView view, ByteWriter writer, Entity[] entities, int tick)
    {
        int idx = tick % entities.Length;
        server.World.Set(entities[idx], new Hp { Value = tick });
        server.Replicator.Tick();
        writer.Reset();
        long id = server.Replicator.Build(view, writer);
        client.Mirror.Apply(writer.WrittenSpan);
        view.Acknowledge(id);
    }

    private static byte[] BuildSeededPacket(ulong seed)
    {
        ReplServer server = new ReplServer(new ReplicationOptions { InterestRadius = 1e6, NearestK = 50, ByteBudget = 8000 });
        ulong state = seed;
        for (int i = 0; i < 50; i++)
        {
            double x = (ReplRng.Next(ref state) % 1000UL) / 10.0;
            double y = (ReplRng.Next(ref state) % 1000UL) / 10.0;
            double z = (ReplRng.Next(ref state) % 1000UL) / 10.0;
            server.Spawn(x, y, z, (int)(ReplRng.Next(ref state) % 100UL));
        }

        server.Replicator.Tick();
        (long _, byte[] bytes) = server.Frame(new ClientView());
        return bytes;
    }
}
