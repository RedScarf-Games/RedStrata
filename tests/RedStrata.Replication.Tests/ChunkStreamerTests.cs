using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Replication.Chunks;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Tests;

/// <summary>Sink that records copies of every payload it is handed.</summary>
internal sealed class ChunkCollectSink : IChunkSink
{
    public readonly List<byte[]> Messages = new List<byte[]>();

    public bool TrySend(ReadOnlySpan<byte> payload)
    {
        Messages.Add(payload.ToArray());
        return true;
    }

    public static ChunkPos PosOf(byte[] msg)
    {
        int x = BinaryPrimitives.ReadInt32LittleEndian(msg.AsSpan(1, 4));
        int z = BinaryPrimitives.ReadInt32LittleEndian(msg.AsSpan(5, 4));
        return new ChunkPos(x, z);
    }
}

/// <summary>Tests for the server-side chunk streamer.</summary>
public sealed class ChunkStreamerTests
{
    private static ChunkStreamer Make(VoxelWorld world, int view, int unload, int budget = 64 * 1024)
    {
        var opts = new ChunkStreamerOptions { ViewRadius = view, UnloadRadius = unload, ByteBudgetPerTick = budget };
        return new ChunkStreamer(world, opts);
    }

    /// <summary>Materializes chunks in a square region by editing one block in each, so the streamer has data to send.</summary>
    private static void Touch(VoxelWorld world, BlockStateId block, int radius)
    {
        for (int cz = -radius; cz <= radius; cz++)
        {
            for (int cx = -radius; cx <= radius; cx++)
            {
                world.SetBlock(new Int3(cx * 16 + 1, 12, cz * 16 + 1), block);
            }
        }
    }

    /// <summary>Ticks until a tick sends nothing, bounded so a bug cannot hang the run.</summary>
    private static void Settle(ChunkStreamer streamer, ChunkPos focus, ChunkCollectSink sink)
    {
        for (int i = 0; i < 500; i++)
        {
            sink.Messages.Clear();
            if (streamer.Tick(focus, sink) == 0) return;
        }
        Assert.Fail("streamer did not settle");
    }

    /// <summary>The first send is the focus chunk and distances from focus never decrease.</summary>
    [Test]
    public void Chunk_NearestFirst_FocusSentFirst()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        Touch(world, plank, 3);
        ChunkStreamer streamer = Make(world, 2, 3);
        var sink = new ChunkCollectSink();
        streamer.Tick(new ChunkPos(0, 0), sink);

        Assert.True(sink.Messages.Count > 1, "expected several chunks in view");
        Assert.Equal(new ChunkPos(0, 0), ChunkCollectSink.PosOf(sink.Messages[0]));
        int last = 0;
        foreach (byte[] msg in sink.Messages)
        {
            ChunkPos p = ChunkCollectSink.PosOf(msg);
            int d = Math.Max(Math.Abs(p.X), Math.Abs(p.Z));
            Assert.True(d >= last, "distance must be nondecreasing");
            last = d;
        }
    }

    /// <summary>A one-byte budget still lets exactly one chunk through per tick.</summary>
    [Test]
    public void Chunk_Budget_OneMessagePerTick()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        Touch(world, plank, 3);
        ChunkStreamer streamer = Make(world, 2, 3, budget: 1);
        var sink = new ChunkCollectSink();
        for (int t = 0; t < 3; t++)
        {
            sink.Messages.Clear();
            int sent = streamer.Tick(new ChunkPos(0, 0), sink);
            Assert.Equal(1, sent);
            Assert.Equal(1, sink.Messages.Count);
        }
    }

    /// <summary>Unchanged chunks are not resent; an edit resends only the affected chunk.</summary>
    [Test]
    public void Chunk_EditPropagates_OnlyChangedChunkResent()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        Touch(world, plank, 3);
        ChunkStreamer streamer = Make(world, 2, 3);
        var sink = new ChunkCollectSink();
        Settle(streamer, new ChunkPos(0, 0), sink);

        sink.Messages.Clear();
        Assert.Equal(0, streamer.Tick(new ChunkPos(0, 0), sink));

        world.SetBlock(new Int3(5, 12, 5), plank);
        sink.Messages.Clear();
        int sent = streamer.Tick(new ChunkPos(0, 0), sink);
        Assert.Equal(1, sent);
        Assert.Equal(new ChunkPos(0, 0), ChunkCollectSink.PosOf(sink.Messages[0]));
        Assert.Equal((byte)ChunkMessages.TypeChunk, sink.Messages[0][0]);
    }

    /// <summary>With IsKnown the client hears of every chunk in view: of one without edits too, and of none that is not loaded yet.</summary>
    [Test]
    public void KnownChunksAreAnnouncedAndOthersWait()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        world.SetBlock(new Int3(1, 12, 1), plank);
        bool all = false;
        var streamer = new ChunkStreamer(world, new ChunkStreamerOptions { ViewRadius = 1, UnloadRadius = 2, IsKnown = p => all || p.X <= 0 });
        ChunkReceiver receiver = ChunkReceiver.WithLimit(ChunkFx.NewWorld(out _), 100);
        void Stream(int expected)
        {
            var sink = new ChunkCollectSink();
            Assert.Equal(expected, streamer.Tick(new ChunkPos(0, 0), sink));
            foreach (byte[] msg in sink.Messages) receiver.Apply(msg);
        }

        Stream(6);
        Assert.False(receiver.Holds(new ChunkPos(1, 0)));
        all = true;
        Stream(3);
        Stream(0);
        Assert.True(receiver.Holds(new ChunkPos(1, 0)));
        world.SetBlock(new Int3(17, 12, 1), plank);
        Stream(1);
        Assert.Equal(null, receiver.Fault);
    }

    /// <summary>Moving the focus far away sends an unload for chunks outside the unload radius.</summary>
    [Test]
    public void Chunk_MoveAway_SendsUnload()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        Touch(world, plank, 3);
        ChunkStreamer streamer = Make(world, 2, 3);
        var sink = new ChunkCollectSink();
        Settle(streamer, new ChunkPos(0, 0), sink);

        sink.Messages.Clear();
        streamer.Tick(new ChunkPos(20, 0), sink);

        bool unloaded = false;
        foreach (byte[] msg in sink.Messages)
        {
            if (msg[0] == ChunkMessages.TypeUnload && ChunkCollectSink.PosOf(msg).Equals(new ChunkPos(0, 0)))
            {
                unloaded = true;
            }
        }
        Assert.True(unloaded, "expected an unload message for the chunk left behind");
    }
}

/// <summary>A channel that takes two messages per tick.</summary>
internal sealed class ChunkNarrowSink : IChunkSink
{
    public readonly List<byte[]> Messages = new List<byte[]>();
    public int Room;

    public bool TrySend(ReadOnlySpan<byte> payload)
    {
        if (Room == 0) return false;
        Room--;
        Messages.Add(payload.ToArray());
        return true;
    }
}

/// <summary>Unloads and a channel that stays full of chunks.</summary>
public sealed class ChunkStreamerFullChannelTests
{
    [Test]
    public void UnloadsGoOutBeforeChunks()
    {
        VoxelWorld world = ChunkFx.NewWorld(out BlockStateId plank);
        for (int x = -2; x <= 22; x++)
            for (int z = -2; z <= 2; z++)
                world.SetBlock(new Int3(x * 16 + 1, 12, z * 16 + 1), plank);
        var streamer = new ChunkStreamer(world, new ChunkStreamerOptions { ViewRadius = 2, UnloadRadius = 3 });
        var sink = new ChunkNarrowSink();
        for (int i = 0; i < 13; i++)
        {
            sink.Room = 2;
            streamer.Tick(new ChunkPos(0, 0), sink);
        }
        Assert.Equal(25, streamer.TrackedCount);

        sink.Messages.Clear();
        for (int i = 0; i < 13; i++)
        {
            sink.Room = 2;
            streamer.Tick(new ChunkPos(20, 0), sink);
        }

        for (int i = 0; i < 25; i++) Assert.Equal((byte)ChunkMessages.TypeUnload, sink.Messages[i][0], "message " + i);
        Assert.Equal((byte)ChunkMessages.TypeChunk, sink.Messages[25][0]);
    }
}
