using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Net.Transport;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>End-to-end tests for <see cref="TransportConnection"/> over a deterministic simulated network.</summary>
public sealed class TransportConnectionTests
{
    private const ulong Token = 0x1234_5678_9ABC_DEF0UL;
    private const ulong Key = 0xC0FFEE1234UL;

    [Test]
    public void TransportConnectionReliableOrderedExactlyOnceInOrderUnderLoss()
    {
        var h = new Harness(loss: 0.2, dup: 0.1, baseMs: 10, jitter: 40, seed: 7);
        int next = 0;
        for (int steps = 0; steps < 200000 && h.Cols[1].Messages.Count < 1000; steps++)
        {
            while (next < 1000 && h.A.Send(0, Index(next))) next++;
            h.Step();
        }
        var msgs = h.Cols[1].Messages;
        Assert.Equal(1000, msgs.Count, "all messages delivered");
        int bad = -1;
        for (int i = 0; i < msgs.Count && bad < 0; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(msgs[i]) != (uint)i) bad = i;
        }
        Assert.True(bad < 0, "in-order exactly-once, first mismatch at " + bad);
    }

    [Test]
    public void TransportConnectionLargeMessageSurvivesTenPercentLoss()
    {
        var h = new Harness(loss: 0.1, dup: 0.0, baseMs: 10, jitter: 5, seed: 3);
        var big = new byte[300 * 1024];
        for (int i = 0; i < big.Length; i++) big[i] = (byte)(i * 31 + 7);
        int tries = 0;
        while (!h.A.Send(0, big) && tries++ < 1000) h.Step();
        for (int s = 0; s < 200000 && h.Cols[1].Messages.Count < 1; s++) h.Step();
        var msgs = h.Cols[1].Messages;
        Assert.Equal(1, msgs.Count, "large message delivered");
        if (msgs.Count != 1) return;
        Assert.Equal(big.Length, msgs[0].Length, "length");
        int bad = -1;
        for (int i = 0; i < big.Length && bad < 0; i++)
        {
            if (msgs[0][i] != big[i]) bad = i;
        }
        Assert.True(bad < 0, "content matches, first mismatch at " + bad);
    }

    [Test]
    public void TransportConnectionUnreliableSequencedDropsStaleMessages()
    {
        var h = new Harness(loss: 0.0, dup: 0.0, baseMs: 5, jitter: 40, seed: 11);
        const int sent = 200;
        for (int i = 0; i < sent; i++)
        {
            h.A.Send(2, Index(i));
            h.Step();
        }
        for (int s = 0; s < 100; s++) h.Step();
        var msgs = h.Cols[1].Messages;
        Assert.True(msgs.Count > 0 && msgs.Count < sent, "some but not all delivered: " + msgs.Count);
        long prev = -1;
        bool increasing = true;
        foreach (byte[] m in msgs)
        {
            long v = BinaryPrimitives.ReadUInt32LittleEndian(m);
            if (v <= prev) increasing = false;
            prev = v;
        }
        Assert.True(increasing, "delivered messages strictly increasing");
        Assert.Equal(sent - 1L, prev, "newest message delivered");
    }

    [Test]
    public void TransportConnectionKeepAliveKeepsIdleConnectionAlive()
    {
        var h = new Harness(loss: 0.0, dup: 0.0, baseMs: 10, jitter: 0, seed: 5);
        for (int s = 0; s < 3 * 10000; s++) h.Step();
        Assert.True(h.A.State == ConnectionState.Connected, "A still connected");
        Assert.True(h.B.State == ConnectionState.Connected, "B still connected");
        Assert.True(h.A.Stats.PacketsSent > 0, "keep-alive packets were sent");
    }

    [Test]
    public void TransportConnectionTimesOutOnSilentPeer()
    {
        var a = new TransportConnection(new NetConfig { ProtocolId = 1 }, Token, new TestProtector(Key), new TestProtector(Key), 0);
        var discard = new DiscardSink();
        long firstDisconnect = -1;
        for (long t = 1; t <= 12000; t++)
        {
            a.Update(t, discard);
            if (a.State == ConnectionState.Disconnected && firstDisconnect < 0) firstDisconnect = t;
        }
        Assert.True(a.State == ConnectionState.Disconnected, "timed out");
        Assert.True(a.Reason == NetReason.Timeout, "reason is Timeout");
        Assert.True(firstDisconnect >= 10000, "not before TimeoutMs, at " + firstDisconnect);
    }

    [Test]
    public void TransportConnectionGracefulDisconnectDeliversReason()
    {
        var h = new Harness(loss: 0.0, dup: 0.0, baseMs: 10, jitter: 0, seed: 9);
        for (int s = 0; s < 100; s++) h.Step();
        h.DisconnectA(NetReason.Graceful);
        for (int s = 0; s < 50; s++) h.Step();
        Assert.True(h.B.State == ConnectionState.Disconnected, "B disconnected");
        Assert.True(h.B.Reason == NetReason.Graceful, "B received Graceful");
        Assert.True(h.A.State == ConnectionState.Disconnected, "A disconnected");
    }

    [Test]
    public void TransportConnectionRejectsWrongTokenTamperedTruncatedAndReplayed()
    {
        var cfg = new NetConfig { ProtocolId = 1 };
        var a = new TransportConnection(cfg, Token, new TestProtector(Key), new TestProtector(Key), 0);
        var b = new TransportConnection(cfg, Token, new TestProtector(Key), new TestProtector(Key), 0);
        var cap = new CaptureSink();
        var msgs = new Collector();
        var packets = new byte[3][];
        for (int i = 0; i < 3; i++)
        {
            cap.Packets.Clear();
            a.Send(0, Index(i));
            a.Update(1 + i, cap);
            Assert.True(cap.Packets.Count > 0, "packet captured for message " + i);
            packets[i] = cap.Packets[0];
        }
        long t = 10;
        Assert.True(b.OnDatagram(packets[0], t, msgs), "valid packet accepted");
        Assert.False(b.OnDatagram(packets[0], t, msgs), "replay rejected");
        byte[] tampered = packets[1].AsSpan().ToArray();
        tampered[tampered.Length - 1] ^= 0x55;
        Assert.False(b.OnDatagram(tampered, t, msgs), "tampered rejected");
        byte[] wrongToken = packets[2].AsSpan().ToArray();
        wrongToken[1] ^= 0xFF;
        Assert.False(b.OnDatagram(wrongToken, t, msgs), "wrong token rejected");
        byte[] truncated = packets[2].AsSpan(0, 10).ToArray();
        Assert.False(b.OnDatagram(truncated, t, msgs), "truncated rejected");
        Assert.True(b.OnDatagram(packets[1], t, msgs), "genuine packet accepted after tamper");
        Assert.True(b.OnDatagram(packets[2], t, msgs), "genuine packet accepted after bad ones");
        ConnectionStats st = b.Stats;
        Assert.True(st.DroppedReplay >= 1, "replay counted");
        Assert.True(st.DroppedAuth >= 1, "tamper counted as auth failure");
        Assert.True(st.DroppedBad >= 2, "wrong token and truncation counted as bad");
        Assert.Equal(3, msgs.Messages.Count, "exactly three messages delivered");
    }

    [Test]
    public void TransportConnectionSendBudgetWithinFifteenPercentOverFiveSeconds()
    {
        const int limit = 65536;
        var h = new Harness(loss: 0.0, dup: 0.0, baseMs: 5, jitter: 0, seed: 13, budget: limit);
        var payload = new byte[1000];
        for (int s = 0; s < 5000; s++)
        {
            h.A.Send(0, payload);
            h.Step();
        }
        long bytes = h.A.Stats.BytesSent;
        double expected = 5.0 * limit;
        Assert.True(bytes >= expected * 0.85 && bytes <= expected * 1.15, "bytes sent in 5 s: " + bytes);
    }

    [Test]
    public void TransportConnectionRttConvergesToSimulatedLatency()
    {
        var h = new Harness(loss: 0.0, dup: 0.0, baseMs: 25, jitter: 0, seed: 17);
        var payload = new byte[10];
        for (int s = 0; s < 5000; s++)
        {
            if (s % 10 == 0) h.A.Send(0, payload);
            h.Step();
        }
        Assert.Near(50.0, h.A.Stats.RttMs, 10.0, "RTT near 50 ms");
    }

    [Test]
    public void TransportConnectionSteadyStateTicksDoNotAllocate()
    {
        var cfg = new NetConfig { ProtocolId = 1 };
        var a = new TransportConnection(cfg, Token, new TestProtector(Key), new TestProtector(Key), 0);
        var b = new TransportConnection(cfg, Token, new TestProtector(Key), new TestProtector(Key), 0);
        var recvA = new CountingSink();
        var recvB = new CountingSink();
        var toB = new DirectSink { Target = b, Sink = recvB };
        var toA = new DirectSink { Target = a, Sink = recvA };
        var msg = new byte[100];
        long now = 0;
        using NoGcScope noGc = NoGcScope.Enter();
        for (int i = 0; i < 2000; i++) AllocStep(a, b, toA, toB, ref now, msg);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) AllocStep(a, b, toA, toB, ref now, msg);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(recvB.Count > 0, "messages flowing");
        Assert.Equal(0L, after - before, "bytes allocated over 1000 steady-state ticks");
    }

    private static void AllocStep(TransportConnection a, TransportConnection b, DirectSink toA, DirectSink toB, ref long now, byte[] msg)
    {
        now++;
        toA.Now = now;
        toB.Now = now;
        if (now % 5 == 0) a.Send(0, msg);
        a.Update(now, toB);
        b.Update(now, toA);
    }

    private static byte[] Index(int i)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)i);
        return b;
    }

    /// <summary>Test-only authenticated protector: XOR keystream plus 8-byte keyed tag over sequence, header and ciphertext.</summary>
    private sealed class TestProtector : IPacketProtector
    {
        private readonly ulong _key;

        public TestProtector(ulong key) { _key = key; }

        public int Overhead => 8;

        public bool Seal(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> plaintext, Span<byte> destination, out int written)
        {
            written = 0;
            if (destination.Length < plaintext.Length + 8) return false;
            for (int i = 0; i < plaintext.Length; i++) destination[i] = (byte)(plaintext[i] ^ KeyByte(sequence, i));
            ulong tag = Tag(sequence, header, destination.Slice(0, plaintext.Length));
            BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(plaintext.Length, 8), tag);
            written = plaintext.Length + 8;
            return true;
        }

        public bool Open(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> ciphertext, Span<byte> destination, out int written)
        {
            written = 0;
            if (ciphertext.Length < 8) return false;
            int n = ciphertext.Length - 8;
            if (destination.Length < n) return false;
            if (BinaryPrimitives.ReadUInt64LittleEndian(ciphertext.Slice(n, 8)) != Tag(sequence, header, ciphertext.Slice(0, n))) return false;
            for (int i = 0; i < n; i++) destination[i] = (byte)(ciphertext[i] ^ KeyByte(sequence, i));
            written = n;
            return true;
        }

        public void Dispose() { }

        private byte KeyByte(ulong seq, int i) => (byte)Mix(_key ^ Mix(seq) ^ (ulong)i);

        private ulong Tag(ulong seq, ReadOnlySpan<byte> header, ReadOnlySpan<byte> body) => Fold(Fold(Mix(_key ^ seq), header), body);

        private static ulong Fold(ulong h, ReadOnlySpan<byte> data)
        {
            foreach (byte b in data) h = Mix(h ^ b);
            return h;
        }

        private static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>Deterministic lossy, duplicating, jittery one-way-per-direction network.</summary>
    private sealed class Sim
    {
        private readonly List<Pkt> _pending = new();
        private ulong _rng;
        private long _now;

        public Sim(ulong seed) { _rng = seed | 1UL; }

        public double Loss;
        public double Dup;
        public int BaseMs;
        public int JitterMs;

        private ulong Next()
        {
            _rng ^= _rng << 13;
            _rng ^= _rng >> 7;
            _rng ^= _rng << 17;
            return _rng;
        }

        private double Uniform() => (Next() >> 11) * (1.0 / 9007199254740992.0);

        public void Enqueue(int to, ReadOnlySpan<byte> datagram)
        {
            if (Uniform() < Loss) return;
            int copies = Uniform() < Dup ? 2 : 1;
            for (int c = 0; c < copies; c++)
            {
                long jitter = JitterMs > 0 ? (long)(Next() % (ulong)(JitterMs + 1)) : 0;
                _pending.Add(new Pkt(_now + BaseMs + jitter, to, datagram.ToArray()));
            }
        }

        public void DeliverDue(long now, TransportConnection[] conns, IMessageSink[] sinks)
        {
            _now = now;
            for (int i = 0; i < _pending.Count;)
            {
                Pkt p = _pending[i];
                if (p.Due > now)
                {
                    i++;
                    continue;
                }
                _pending.RemoveAt(i);
                conns[p.To].OnDatagram(p.Data, now, sinks[p.To]);
            }
        }

        private readonly struct Pkt
        {
            public readonly long Due;
            public readonly int To;
            public readonly byte[] Data;

            public Pkt(long due, int to, byte[] data)
            {
                Due = due;
                To = to;
                Data = data;
            }
        }
    }

    private sealed class Harness
    {
        private readonly Sim _net;
        private readonly TransportConnection[] _conns;
        private readonly Endpoint[] _eps;
        private long _now;

        public readonly TransportConnection A;
        public readonly TransportConnection B;
        public readonly Collector[] Cols = { new Collector(), new Collector() };

        public Harness(double loss, double dup, int baseMs, int jitter, ulong seed, int budget = 0)
        {
            _net = new Sim(seed) { Loss = loss, Dup = dup, BaseMs = baseMs, JitterMs = jitter };
            var cfg = new NetConfig { ProtocolId = 1, SendBudgetBytesPerSecond = budget };
            A = new TransportConnection(cfg, Token, new TestProtector(Key), new TestProtector(Key), 0);
            B = new TransportConnection(cfg, Token, new TestProtector(Key), new TestProtector(Key), 0);
            _conns = new[] { A, B };
            _eps = new[] { new Endpoint(_net, 1), new Endpoint(_net, 0) };
        }

        public void Step()
        {
            _now++;
            _net.DeliverDue(_now, _conns, Cols);
            A.Update(_now, _eps[0]);
            B.Update(_now, _eps[1]);
        }

        public void DisconnectA(NetReason reason) => A.Disconnect(reason, _now, _eps[0]);
    }

    private sealed class Endpoint : IDatagramSink
    {
        private readonly Sim _net;
        private readonly int _to;

        public Endpoint(Sim net, int to)
        {
            _net = net;
            _to = to;
        }

        public void Send(ReadOnlySpan<byte> datagram) => _net.Enqueue(_to, datagram);
    }

    private sealed class Collector : IMessageSink
    {
        public readonly List<byte[]> Messages = new();

        public void OnMessage(byte channel, ReadOnlySpan<byte> payload) => Messages.Add(payload.ToArray());
    }

    private sealed class CountingSink : IMessageSink
    {
        public int Count;

        public void OnMessage(byte channel, ReadOnlySpan<byte> payload) => Count++;
    }

    private sealed class DiscardSink : IDatagramSink
    {
        public void Send(ReadOnlySpan<byte> datagram) { }
    }

    private sealed class CaptureSink : IDatagramSink
    {
        public readonly List<byte[]> Packets = new();

        public void Send(ReadOnlySpan<byte> datagram) => Packets.Add(datagram.ToArray());
    }

    private sealed class DirectSink : IDatagramSink
    {
        public TransportConnection Target = null!;
        public IMessageSink Sink = null!;
        public long Now;

        public void Send(ReadOnlySpan<byte> datagram) => Target.OnDatagram(datagram, Now, Sink);
    }
}
