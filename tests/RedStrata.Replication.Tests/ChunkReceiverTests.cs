using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Replication.Chunks;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Tests;

/// <summary>Tests for the client-side chunk receiver.</summary>
public sealed class ChunkReceiverTests
{
    /// <summary>A chunk outside the accept radius is ignored.</summary>
    [Test]
    public void Chunk_Receiver_IgnoresOutOfRadius()
    {
        VoxelWorld client = ChunkFx.NewWorld(out _);
        var receiver = new ChunkReceiver(client, 1);
        receiver.SetFocus(new ChunkPos(0, 0));

        var w = new ByteWriter();
        ChunkMessages.WriteChunk(w, new ChunkPos(10, 10), 1, null);
        bool accepted = receiver.Apply(w.WrittenSpan);

        Assert.False(accepted, "out-of-radius chunk must be rejected");
        Assert.Equal(0, receiver.LoadedCount);
    }

    /// <summary>The channel does not keep the order: what a newer message overtook must not undo it.</summary>
    [Test]
    public void LateChunkMessagesChangeNothing()
    {
        var pos = new ChunkPos(3, -2);
        byte[] Chunk(ulong order)
        {
            using var w = new ByteWriter();
            ChunkMessages.WriteChunk(w, pos, order, null);
            return w.ToArray();
        }

        byte[] Unload(ulong order)
        {
            using var w = new ByteWriter();
            ChunkMessages.WriteUnload(w, pos, order);
            return w.ToArray();
        }

        ChunkReceiver receiver = ChunkReceiver.WithLimit(ChunkFx.NewWorld(out _), 10);
        int changes = 0;
        receiver.Changed += p => { if (p == pos) changes++; };
        Assert.True(receiver.Apply(Chunk(1)));
        Assert.True(receiver.Apply(Chunk(3)), "sent again after the unload, and came first");
        Assert.False(receiver.Apply(Unload(2)));
        Assert.True(receiver.Holds(pos));
        Assert.True(receiver.Apply(Unload(5)));
        Assert.False(receiver.Apply(Chunk(4)));
        Assert.False(receiver.Holds(pos));

        receiver = ChunkReceiver.WithLimit(ChunkFx.NewWorld(out _), 10);
        Assert.False(receiver.Apply(Unload(2)), "nothing is here yet");
        Assert.False(receiver.Apply(Chunk(1)));
        Assert.True(receiver.Apply(Chunk(3)));
        Assert.Equal((1, 3), (receiver.LoadedCount, changes));
        Assert.Equal(null, receiver.Fault);
    }

    /// <summary>A server cannot fill the memory of the client, and nothing it sends makes the receiver throw.</summary>
    [Test]
    public void ReceiverIsBoundedAndReportsBadMessages()
    {
        ChunkReceiver receiver = ChunkReceiver.WithLimit(ChunkFx.NewWorld(out _), 10);
        using var w = new ByteWriter();
        ulong order = 0;
        void Send(int x, int z)
        {
            w.Reset();
            ChunkMessages.WriteChunk(w, new ChunkPos(x, z), ++order, null);
            receiver.Apply(w.WrittenSpan);
        }

        for (int i = 0; i < 10; i++) Send(i, i * 1000);
        Assert.Equal((10, null), (receiver.LoadedCount, receiver.Fault));
        Send(3, 3000);
        Assert.Equal(null, receiver.Fault, "a chunk that is here can change");
        Send(50, 50);
        Assert.Equal(10, receiver.LoadedCount);
        Assert.NotNull(receiver.Fault);

        foreach (ChunkReceiver r in new[] { ChunkReceiver.WithLimit(ChunkFx.NewWorld(out _), 10), new ChunkReceiver(ChunkFx.NewWorld(out _), 4) })
        {
            receiver = r;
            Send(int.MinValue, int.MaxValue);
            Assert.Equal(0, r.LoadedCount);
            Assert.NotNull(r.Fault);
        }

        ulong seed = 5;
        for (int i = 0; i < 20_000; i++)
        {
            var bytes = new byte[ReplRng.Next(ref seed) % 60];
            for (int b = 0; b < bytes.Length; b++) bytes[b] = (byte)ReplRng.Next(ref seed);
            if (bytes.Length > 0) bytes[0] = (byte)(0x10 + (bytes[0] & 1));
            if (bytes.Length > 17) bytes[17] = 0;
            receiver.Apply(bytes);
        }
    }

    /// <summary>A truncated chunk message is rejected without throwing.</summary>
    [Test]
    public void Chunk_Receiver_MalformedDropped()
    {
        VoxelWorld client = ChunkFx.NewWorld(out _);
        var receiver = new ChunkReceiver(client, 4);
        receiver.SetFocus(new ChunkPos(0, 0));

        bool accepted = receiver.Apply(new byte[] { ChunkMessages.TypeChunk, 1 });
        Assert.False(accepted, "truncated message must be rejected");
    }

    /// <summary>A base-only message in radius is accepted (no delta to apply).</summary>
    [Test]
    public void Chunk_Receiver_BaseOnlyAccepted()
    {
        VoxelWorld client = ChunkFx.NewWorld(out _);
        var receiver = new ChunkReceiver(client, 4);
        receiver.SetFocus(new ChunkPos(0, 0));

        var w = new ByteWriter();
        ChunkMessages.WriteChunk(w, new ChunkPos(0, 0), 1, null);
        Assert.True(receiver.Apply(w.WrittenSpan), "base-only in radius must be accepted");
    }

    /// <summary>Heights of partly filled cells arrive with the chunk.</summary>
    [Test]
    public void Chunk_Receiver_BringsPartlyFilledCells()
    {
        VoxelWorld server = ChunkFx.NewWorld(out _);
        Assert.True(server.Materials.TryGetMaterial("test:chunk_sand", out MaterialId sand), "no sand");
        server.SetSurface(5, 5, new Fixed(12 * 256 + 77), sand);
        server.Seal();
        var pos = new ChunkPos(0, 0);
        Assert.True(server.CaptureSnapshots(pos).TryGet(pos, out ChunkSnapshot? snap) && snap is not null, "server snapshot missing");

        VoxelWorld client = ChunkFx.NewWorld(out _);
        var receiver = new ChunkReceiver(client, 4);
        receiver.SetFocus(pos);
        using var w = new ByteWriter();
        ChunkMessages.WriteChunk(w, pos, ChunkMessages.VersionOf(snap!), snap);
        Assert.True(receiver.Apply(w.WrittenSpan), "chunk with fills must be accepted");

        Assert.Equal((byte)77, client.Cell(new Int3(5, 12, 5)).Fill);
        Assert.SequenceEqual(ChunkFx.Canonical(server, pos), ChunkFx.Canonical(client, pos));
    }

    /// <summary>A server-produced chunk applied on a fresh client world matches the server bytes.</summary>
    [Test]
    public void Chunk_Receiver_RoundTripMatchesServer()
    {
        VoxelWorld server = ChunkFx.NewWorld(out BlockStateId plank);
        server.SetBlock(new Int3(5, 12, 5), plank);
        server.Seal();

        VoxelWorld client = ChunkFx.NewWorld(out _);
        var receiver = new ChunkReceiver(client, 4);
        receiver.SetFocus(new ChunkPos(0, 0));

        var snaps = server.CaptureSnapshots(new ChunkPos(0, 0));
        Assert.True(snaps.TryGet(new ChunkPos(0, 0), out ChunkSnapshot? snap) && snap is not null,
            "server snapshot missing");

        var w = new ByteWriter();
        ChunkMessages.WriteChunk(w, new ChunkPos(0, 0), ChunkMessages.VersionOf(snap!), snap);
        Assert.True(receiver.Apply(w.WrittenSpan), "full chunk must be accepted");

        byte[] expected = ChunkFx.Canonical(server, new ChunkPos(0, 0));
        byte[] actual = ChunkFx.Canonical(client, new ChunkPos(0, 0));
        Assert.SequenceEqual<byte>(expected, actual, "client chunk must equal server chunk");
    }
}
