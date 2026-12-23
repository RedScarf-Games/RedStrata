using System;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Net.Transport;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>Transport channel tests: frames, send/receive channels, reassembly. Packets are moved as bytes, no sockets.</summary>
public sealed class TransportChannelTests
{
    private const int Max = 1 << 20;
    private const int FragPayload = 1000;
    private const int BodyCap = 1200;

    private sealed class Collector : IMessageSink
    {
        public readonly List<byte[]> Messages = new();
        public void OnMessage(byte channel, ReadOnlySpan<byte> payload) => Messages.Add(payload.ToArray());
    }

    private sealed class CountSink : IMessageSink
    {
        public long Count;
        public bool Ok = true;
        public void OnMessage(byte channel, ReadOnlySpan<byte> payload)
        {
            int v = payload[0] | (payload[1] << 8);
            if (v != (int)(Count & 0xFFFF)) Ok = false;
            Count++;
        }
    }

    private static int Pack(SendChannel s, ulong seq, long now, int rto, byte[] buf)
    {
        int off = 0;
        s.WriteFrames(seq, buf, ref off, now, rto);
        return off;
    }

    private static List<byte[]> Drain(SendChannel s, ulong firstSeq, long now, int rto)
    {
        var list = new List<byte[]>();
        var buf = new byte[BodyCap];
        for (int i = 0; i < 100000; i++)
        {
            int n = Pack(s, firstSeq + (ulong)i, now, rto, buf);
            if (n == 0) break;
            list.Add(buf.AsSpan(0, n).ToArray());
        }
        return list;
    }

    private static void Feed(ReadOnlySpan<byte> packet, ChannelKind[] kinds, ReceiveChannel rc, long now, IMessageSink sink)
    {
        int pos = 0;
        while (true)
        {
            ParseStatus st = FrameCodec.Parse(packet, ref pos, kinds, Max, out FrameHeader h, out ReadOnlySpan<byte> payload);
            if (st == ParseStatus.End) return;
            if (st == ParseStatus.Malformed) { Assert.Fail("unexpected malformed packet"); return; }
            rc.OnFrame(h, payload, sink);
        }
    }

    private static void Shuffle<T>(List<T> list, Random rng)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private static ParseStatus ParseFirst(byte[] data, ChannelKind[] kinds)
    {
        int pos = 0;
        return FrameCodec.Parse(data, ref pos, kinds, Max, out _, out _);
    }

    [Test]
    public void TransportChannelFrameRoundTrip()
    {
        var h = new FrameHeader { Channel = 2, Reliable = true, Fragment = true, Seq = 65000, Group = 65000, Index = 3, Count = 9, Length = 5 };
        byte[] pl = { 1, 2, 3, 4, 5 };
        byte[] body = new byte[64];
        int off = 0;
        Assert.True(FrameCodec.TryWrite(body, ref off, h, pl));
        ChannelKind[] kinds = { ChannelKind.UnreliableSequenced, ChannelKind.Unreliable, ChannelKind.ReliableUnordered };
        int pos = 0;
        ParseStatus st = FrameCodec.Parse(body.AsSpan(0, off), ref pos, kinds, Max, out FrameHeader g, out ReadOnlySpan<byte> gp);
        Assert.Equal(ParseStatus.Frame, st);
        Assert.Equal<int>(2, g.Channel);
        Assert.True(g.Reliable && g.Fragment);
        Assert.Equal<int>(65000, g.Seq);
        Assert.Equal<int>(65000, g.Group);
        Assert.Equal<int>(3, g.Index);
        Assert.Equal<int>(9, g.Count);
        Assert.Equal<int>(5, g.Length);
        Assert.True(gp.SequenceEqual(pl));
        Assert.Equal(ParseStatus.End, FrameCodec.Parse(body.AsSpan(0, off), ref pos, kinds, Max, out _, out _));
    }

    [Test]
    public void TransportChannelRejectsMalformed()
    {
        ChannelKind[] two = { ChannelKind.Unreliable, ChannelKind.ReliableOrdered };
        byte[] badChannel = { 5, 0x00, 1, 0, 1, 0xAA };
        Assert.Equal(ParseStatus.Malformed, ParseFirst(badChannel, two));
        Assert.False(FrameCodec.Validate(badChannel, two, Max));

        byte[] lengthOverflow = { 0, 0, 1, 0, 0x7F };
        Assert.Equal(ParseStatus.Malformed, ParseFirst(lengthOverflow, two));
        Assert.False(FrameCodec.Validate(lengthOverflow, two, Max));

        byte[] hugeFragCount = { 1, 0x03, 1, 0, 0, 0, 0, 0, 0xFF, 0xFF, 1, 0xAA };
        Assert.Equal(ParseStatus.Malformed, ParseFirst(hugeFragCount, two));
        Assert.False(FrameCodec.Validate(hugeFragCount, two, Max));

        byte[] full = new byte[32];
        int off = 0;
        Assert.True(FrameCodec.TryWrite(full, ref off, new FrameHeader { Channel = 0, Seq = 1, Length = 4 }, new byte[] { 1, 2, 3, 4 }));
        Assert.True(FrameCodec.Validate(full.AsSpan(0, off).ToArray(), two, Max));
        Assert.Equal(ParseStatus.Malformed, ParseFirst(full.AsSpan(0, off - 1).ToArray(), two));
        Assert.False(FrameCodec.Validate(full.AsSpan(0, off - 1).ToArray(), two, Max));
    }

    [Test]
    public void TransportChannelOrderedDeliversShuffledWithDuplicates()
    {
        ChannelKind[] kinds = { ChannelKind.ReliableOrdered };
        using var s = new SendChannel(ChannelKind.ReliableOrdered, 0, Max, FragPayload, 1 << 20);
        using var r = new ReceiveChannel(ChannelKind.ReliableOrdered, 0, Max);
        for (int i = 0; i < 50; i++)
        {
            var m = new byte[100];
            m[0] = (byte)i;
            Assert.True(s.Enqueue(m));
        }
        var packets = Drain(s, 1, 0, 1000);
        var rng = new Random(42);
        Shuffle(packets, rng);
        for (int i = 0; i < 10; i++) packets.Add(packets[rng.Next(packets.Count)]);
        var sink = new Collector();
        foreach (var p in packets) Feed(p, kinds, r, 0, sink);
        Assert.Equal(50, sink.Messages.Count);
        for (int i = 0; i < 50; i++) Assert.Equal((byte)i, sink.Messages[i][0]);
    }

    [Test]
    public void TransportChannelUnorderedExactlyOnce()
    {
        ChannelKind[] kinds = { ChannelKind.ReliableUnordered };
        using var s = new SendChannel(ChannelKind.ReliableUnordered, 0, Max, FragPayload, 1 << 20);
        using var r = new ReceiveChannel(ChannelKind.ReliableUnordered, 0, Max);
        for (int i = 0; i < 30; i++) Assert.True(s.Enqueue(new byte[] { (byte)i }));
        var packets = Drain(s, 1, 0, 1000);
        var rng = new Random(7);
        Shuffle(packets, rng);
        for (int i = 0; i < 15; i++) packets.Add(packets[rng.Next(packets.Count)]);
        var sink = new Collector();
        foreach (var p in packets) Feed(p, kinds, r, 0, sink);
        Assert.Equal(30, sink.Messages.Count);
        int sum = 0;
        foreach (var m in sink.Messages) sum += m[0];
        Assert.Equal(435, sum);
    }

    [Test]
    public void TransportChannelSequencedDropsStale()
    {
        ChannelKind[] kinds = { ChannelKind.UnreliableSequenced };
        using var s = new SendChannel(ChannelKind.UnreliableSequenced, 0, Max, FragPayload, 1 << 20);
        using var r = new ReceiveChannel(ChannelKind.UnreliableSequenced, 0, Max);
        var packets = new List<byte[]>();
        var buf = new byte[BodyCap];
        for (int i = 0; i < 5; i++)
        {
            Assert.True(s.Enqueue(new byte[] { (byte)i }));
            int n = Pack(s, (ulong)i + 1, 0, 1000, buf);
            packets.Add(buf.AsSpan(0, n).ToArray());
        }
        var sink = new Collector();
        int[] order = { 0, 2, 1, 4, 3 };
        foreach (int idx in order) Feed(packets[idx], kinds, r, 0, sink);
        Assert.Equal(3, sink.Messages.Count);
        Assert.Equal<byte>(0, sink.Messages[0][0]);
        Assert.Equal<byte>(2, sink.Messages[1][0]);
        Assert.Equal<byte>(4, sink.Messages[2][0]);
    }

    [Test]
    public void TransportChannelFragmentedReassemblyShuffled()
    {
        ChannelKind[] kinds = { ChannelKind.ReliableOrdered };
        const int size = 300 * 1024;
        var big = new byte[size];
        for (int i = 0; i < size; i++) big[i] = (byte)(i * 7);
        using var s = new SendChannel(ChannelKind.ReliableOrdered, 0, Max, FragPayload, 2 * Max);
        using var r = new ReceiveChannel(ChannelKind.ReliableOrdered, 0, Max);
        Assert.True(s.Enqueue(big));
        var packets = Drain(s, 1, 0, 1000);
        var rng = new Random(99);
        Shuffle(packets, rng);
        for (int i = 0; i < packets.Count; i += 7) packets.Add(packets[i]);
        var sink = new Collector();
        foreach (var p in packets) Feed(p, kinds, r, 0, sink);
        Assert.Equal(1, sink.Messages.Count);
        Assert.Equal(size, sink.Messages[0].Length);
        Assert.True(sink.Messages[0].AsSpan().SequenceEqual(big));
    }

    [Test]
    public void TransportChannelReassemblerKeepsGroupsAndRefusesBeyondBounds()
    {
        var r = new Reassembler(Max, 2 * Max);
        var p = new byte[64];
        Assert.True(r.Add(1, 1, 2, p, 0, out byte[]? done, out _)); // last fragment first
        Assert.Null(done);
        Assert.Equal(64L, r.InFlightBytes);
        Assert.True(r.Add(1, 1, 2, p, 0, out done, out _));
        Assert.Null(done);
        Assert.True(r.Add(1, 0, 2, p, 0, out done, out int len));
        Assert.True(done != null);
        Assert.Equal(128, len);
        r.Release(done!);
        Assert.Equal(0L, r.InFlightBytes);

        var big = new byte[1024];
        Assert.True(r.Add(2, 0, 2, big, 0, out _, out _));
        Assert.False(r.Add(2 + Reassembler.MaxGroups, 0, 2, big, 0, out _, out _), "no free slot for this sequence");
        Assert.False(r.Add(3, 0, 2, big, 2 * Max, out _, out _), "no bytes left");
        Assert.False(r.Add(4, 0, 2000, big, 0, out _, out _), "longer than the largest message");
        Assert.False(r.Add(5, 0, 2, Array.Empty<byte>(), 0, out _, out _), "empty fragment");
        Assert.Equal(1025L, r.InFlightBytes);
        r.Clear();
        Assert.Equal(0L, r.InFlightBytes);
    }

    [Test]
    public void TransportChannelResendUntilAcked()
    {
        using var s = new SendChannel(ChannelKind.ReliableOrdered, 0, Max, FragPayload, 1 << 20);
        var buf = new byte[BodyCap];
        Assert.True(s.Enqueue(new byte[10]));
        Assert.True(Pack(s, 1, 0, 100, buf) > 0);
        Assert.Equal(0, Pack(s, 2, 50, 100, buf));
        Assert.True(Pack(s, 3, 100, 100, buf) > 0);
        s.OnPacketAcked(3);
        Assert.Equal(0, Pack(s, 4, 300, 100, buf));
        Assert.Equal(0, s.PendingMessages);
        Assert.Equal(0, s.QueuedBytes);
    }

    [Test]
    public void TransportChannelQueueFullBackpressure()
    {
        using var s = new SendChannel(ChannelKind.ReliableOrdered, 0, Max, FragPayload, 2500);
        Assert.True(s.Enqueue(new byte[1000]));
        Assert.True(s.Enqueue(new byte[1000]));
        Assert.False(s.Enqueue(new byte[1000]));
        Assert.Equal(2000, s.QueuedBytes);
        Assert.False(s.Enqueue(new byte[Max + 1]));
    }

    [Test]
    public void TransportChannelSeqWraparound70kMessages()
    {
        ChannelKind[] kinds = { ChannelKind.ReliableOrdered };
        using var s = new SendChannel(ChannelKind.ReliableOrdered, 0, Max, FragPayload, 1 << 20);
        using var r = new ReceiveChannel(ChannelKind.ReliableOrdered, 0, Max);
        var sink = new CountSink();
        var buf = new byte[BodyCap];
        var msg = new byte[2];
        for (int i = 0; i < 70000; i++)
        {
            msg[0] = (byte)i;
            msg[1] = (byte)(i >> 8);
            Assert.True(s.Enqueue(msg));
            int n = Pack(s, (ulong)i + 1, i, 1000, buf);
            Feed(buf.AsSpan(0, n), kinds, r, i, sink);
            s.OnPacketAcked((ulong)i + 1);
        }
        Assert.Equal(70000L, sink.Count);
        Assert.True(sink.Ok);
    }

    [Test]
    public void TransportChannelZeroAllocAfterWarmup()
    {
        ChannelKind[] kinds = { ChannelKind.ReliableOrdered };
        using var s = new SendChannel(ChannelKind.ReliableOrdered, 0, Max, FragPayload, 1 << 20);
        using var r = new ReceiveChannel(ChannelKind.ReliableOrdered, 0, Max);
        var sink = new CountSink();
        var buf = new byte[BodyCap];
        var msg = new byte[16];
        ulong seq = 1;
        using NoGcScope noGc = NoGcScope.Enter();
        for (int i = 0; i < 200; i++)
        {
            Assert.True(s.Enqueue(msg));
            int n = Pack(s, seq, i, 1000, buf);
            Feed(buf.AsSpan(0, n), kinds, r, i, sink);
            s.OnPacketAcked(seq++);
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(s.Enqueue(msg));
            int n = Pack(s, seq, i, 1000, buf);
            Feed(buf.AsSpan(0, n), kinds, r, i, sink);
            s.OnPacketAcked(seq++);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }
}
