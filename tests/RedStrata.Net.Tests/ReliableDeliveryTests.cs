using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Net.Tests.Support;
using RedStrata.Net.Transport;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>
/// Reliable channels never lose an acknowledged payload: two connections over a
/// <see cref="SimulatedNetwork"/>, and hand-built packets for hostile peers.
/// </summary>
public sealed class ReliableDeliveryTests
{
    private const ulong Token = 42;
    private const byte Ordered = 0;
    private const byte Unordered = 3;

    [Test]
    public void ReliableDelivery1000ByteMessages() => RunMatrix(1000, 100);

    [Test]
    public void ReliableDelivery1500ByteMessages() => RunMatrix(1500, 100);

    [Test]
    public void ReliableDelivery3000ByteMessages() => RunMatrix(3000, 100);

    [Test]
    public void ReliableDelivery16000ByteMessages() => RunMatrix(16000, 40);

    [Test]
    public void ReliableDeliveryLargestMessages() => RunMatrix(1 << 20, 2);

    [Test]
    public void ReliableDeliverySlowMessageOutlastsConnectionTimeout()
    {
        foreach (byte channel in new[] { Ordered, Unordered })
        {
            var config = new NetConfig { ProtocolId = 1, TimeoutMs = 1000, KeepAliveMs = 200, SendBudgetBytesPerSecond = 8000 };
            using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 });
            link.Transfer(channel, size: 40_000, count: 2, deadlineMs: 60_000, "slow channel " + channel);
        }
    }

    [Test]
    public void ReliableDeliverySteadyStreamIsAcknowledgedWithoutResends()
    {
        // Data arrives in every update and nothing is lost, so nothing may be sent twice.
        var config = new NetConfig { ProtocolId = 1, SendBudgetBytesPerSecond = 4 << 20 };
        using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 30 });
        link.Transfer(Ordered, size: 1000, count: 3000, deadlineMs: 30_000, "steady stream");
        Assert.Equal(0L, link.Resends);
    }

    [Test]
    public void ReliableDeliveryFillsWindowWhileOldestMessageIsBlocked()
    {
        // Everything behind the blocked message arrives and waits; more than the receiver may hold is queued.
        foreach (byte channel in new[] { Ordered, Unordered })
        {
            foreach (int size in new[] { 1000, 4000, 30_000 })
            {
                var config = new NetConfig { ProtocolId = 1, MaxMessageSize = 32_768, SendBudgetBytesPerSecond = 2_000_000 };
                using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 });
                link.BlockFirstMessageUntilMs = 3000;
                link.Transfer(channel, size, count: 400, deadlineMs: 120_000, $"blocked head, channel {channel}, {size} B");
            }
        }
    }

    [Test]
    public void ReliableDeliveryClosesPeerThatNeverFinishesGroups()
    {
        // Many small groups, first fragment only and last fragment only.
        foreach (byte channel in new[] { Ordered, Unordered })
        {
            foreach (ushort index in new ushort[] { 0, 1 })
            {
                using var peer = new HostilePeer(new NetConfig { ProtocolId = 1 });
                for (int seq = 0; seq < 1000; seq++) peer.Fragment(channel, (ushort)seq, index, 2, 1000);
                peer.AssertClosed($"channel {channel}, fragment {index}");
            }
        }
    }

    [Test]
    public void ReliableDeliveryClosesPeerThatOpensTooManyBytes()
    {
        using var peer = new HostilePeer(new NetConfig { ProtocolId = 1, MaxMessageSize = 100_000 });
        for (ushort seq = 0; seq < 4; seq++) peer.Fragment(Unordered, seq, 0, 100, 1000);
        peer.AssertClosed("400000 bytes of open groups");
    }

    [Test]
    public void ReliableDeliveryClosesPeerThatOverfillsOrderedWindow()
    {
        var config = new NetConfig { ProtocolId = 1, MaxMessageSize = 4000 };
        using (var peer = new HostilePeer(config))
        {
            for (ushort seq = 1; seq <= 12; seq++) peer.Message(Ordered, seq, 1000);
            peer.AssertClosed("12000 bytes behind a missing message");
        }

        using (var peer = new HostilePeer(config))
        {
            peer.Message(Ordered, 5000, 10);
            peer.AssertClosed("message far beyond the window");
        }
    }

    [Test]
    public void ReliableDeliveryClosesPeerThatSendsImpossibleFragments()
    {
        var config = new NetConfig { ProtocolId = 1, MaxMessageSize = 4000 };
        using (var peer = new HostilePeer(config))
        {
            peer.Fragment(Unordered, 0, 0, 3, 1000);
            peer.Fragment(Unordered, 0, 1, 3, 900);
            peer.AssertClosed("fragment sizes differ");
        }

        using (var peer = new HostilePeer(config))
        {
            peer.Fragment(Unordered, 0, 2, 3, 1000);
            peer.Fragment(Unordered, 0, 0, 3, 900);
            peer.AssertClosed("last fragment larger than the others");
        }

        using (var peer = new HostilePeer(config))
        {
            peer.Fragment(Unordered, 0, 0, 9, 1000);
            peer.AssertClosed("message larger than the maximum");
        }

        using (var peer = new HostilePeer(config))
        {
            peer.Raw([Unordered, 0x01, 0, 0, 0x7F]);
            peer.AssertClosed("truncated frame");
        }
    }

    [Test]
    public void ReliableDeliveryKeepsPeerWithinLimits()
    {
        using var peer = new HostilePeer(new NetConfig { ProtocolId = 1 });
        for (int seq = 0; seq < 200; seq++) peer.Fragment(Unordered, (ushort)seq, 1, 2, 500);
        peer.Update(1);
        Assert.Equal(ConnectionState.Connected, peer.Connection.State);
        for (int seq = 0; seq < 200; seq++) peer.Fragment(Unordered, (ushort)seq, 0, 2, 1000);
        peer.Update(2);
        Assert.Equal(ConnectionState.Connected, peer.Connection.State);
        Assert.Equal(200, peer.Delivered);
    }

    [Test]
    public void ReliableDeliveryTellsRemoteClientAboutProtocolError() => RunSizeMismatch(serverDetects: false);

    [Test]
    public void ReliableDeliveryTellsRemoteServerAboutProtocolError() => RunSizeMismatch(serverDetects: true);

    [Test]
    public void ReliableDeliveryDisconnectAfterProtocolErrorStillTellsPeer()
    {
        var sent = new List<byte[]>();
        using var peer = new HostilePeer(new NetConfig { ProtocolId = 1 }) { Sent = sent };
        peer.Raw([Unordered, 0x01, 0, 0, 0x7F]);
        peer.Connection.Disconnect(NetReason.Graceful, 2, peer);
        peer.Update(3);
        Assert.Equal(3, sent.Count);
        foreach (byte[] datagram in sent)
        {
            Assert.Equal(PacketHeader.TypeDisconnect, datagram[0]);
            Assert.Equal((byte)NetReason.ProtocolError, datagram[PacketHeader.Size]);
        }
    }

    [Test]
    public void ReliableDeliveryClosesPeerThatJumpsAheadUnordered()
    {
        var config = new NetConfig { ProtocolId = 1 };
        using (var peer = new HostilePeer(config))
        {
            peer.Message(Unordered, 0, 10);
            peer.Message(Unordered, 256, 10);
            peer.Update(1);
            Assert.Equal(ConnectionState.Connected, peer.Connection.State);
            peer.Message(Unordered, 513, 10);
            peer.AssertClosed("message 257 above the highest accepted one");
        }

        using (var peer = new HostilePeer(config))
        {
            peer.Fragment(Unordered, 256, 0, 2, 1000);
            peer.AssertClosed("fragment beyond the first window");
        }
    }

    [Test]
    public void ReliableDeliveryUnorderedSurvivesSequenceWraparoundUnderLoss()
    {
        var config = new NetConfig { ProtocolId = 1, SendBudgetBytesPerSecond = 16 << 20 };
        using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 5, JitterMs = 3, Loss = 0.05, Seed = 7 });
        link.Transfer(Unordered, size: 8, count: 70_000, deadlineMs: 120_000, "wraparound");
    }

    [Test]
    public void ReliableDeliverySequenceWindowClearsAcrossItsEnd()
    {
        var window = new SeqWindow();
        for (int i = 0; i < 1100; i++) Assert.True(window.Accept((ushort)i));
        // A jump over the end of the ring forgets exactly what it passes.
        Assert.True(window.Accept(2100));
        Assert.True(window.Fresh(1100));
        Assert.True(window.Fresh(2099));
        Assert.False(window.Accept(1090));
        Assert.False(window.Accept(2100));
        Assert.True(window.Accept(30_000));
        for (int i = 30_000 - SeqWindow.Size + 1; i < 30_000; i++) Assert.True(window.Fresh((ushort)i), "slot " + i);
    }

    [Test]
    public void ReliableDeliverySentPacketLogFindsFramesByPacket()
    {
        var log = new SentPacketLog();
        for (int i = 0; i < 3000; i++) log.Add((ulong)(i / 3 * 2 + 1), (ulong)i, i);
        // The last 1024 frames remain: 1976..2999. Frames 2001..2003 went in packet 1335.
        Assert.False(log.TryTake(1, out _, out _), "overwritten");
        Assert.False(log.TryTake(1336, out _, out _), "packet without frames");
        Assert.False(log.TryTake(5000, out _, out _), "not sent");
        for (int i = 2001; i <= 2003; i++)
        {
            Assert.True(log.TryTake(1335, out ulong id, out int frag));
            Assert.Equal((ulong)i, id);
            Assert.Equal(i, frag);
        }

        Assert.False(log.TryTake(1335, out _, out _));
        Assert.True(log.TryTake(1999, out ulong last, out _));
        Assert.Equal(2997UL, last);
    }

    [Test]
    public void ReliableDeliveryReachesSendRateAtAnyUpdateRate()
    {
        foreach (int tickMs in new[] { 100, 50, 16 })
        {
            var config = new NetConfig { ProtocolId = 1 };
            using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 }) { TickMs = tickMs };
            double rate = link.Throughput(Ordered, 1000);
            Assert.True(rate >= 0.9 * config.SendBudgetBytesPerSecond, $"{tickMs} ms updates: {rate / 1024:F0} KiB/s");
            Assert.True(link.Resends == 0, $"{tickMs} ms updates: {link.Resends} resends");
        }
    }

    [Test]
    public void ReliableDeliveryBurstFitsSmallRouterQueue()
    {
        // 1 MiB/s bottleneck that holds 32 KiB; at 20 updates a second a burst is about 27 KiB.
        var config = new NetConfig { ProtocolId = 1 };
        using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 })
        {
            TickMs = 50, BottleneckBytesPerMs = 1048, BottleneckQueueBytes = 32 * 1024,
        };
        double rate = link.Throughput(Ordered, 1000);
        Assert.Equal(0, link.BottleneckDrops);
        Assert.True(rate >= 0.9 * config.SendBudgetBytesPerSecond, $"{rate / 1024:F0} KiB/s");
    }

    [Test]
    public void ReliableDeliveryBurstBacksOffWhenQueueIsShorterThanAnUpdate()
    {
        // 50 ms at the full rate is 26 KiB, more than the queue holds.
        var config = new NetConfig { ProtocolId = 1 };
        using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 })
        {
            TickMs = 50, BottleneckBytesPerMs = 1048, BottleneckQueueBytes = 16 * 1024,
        };
        double rate = link.Throughput(Ordered, 1000);
        Assert.True(rate >= 200 * 1024, $"{rate / 1024:F0} KiB/s");
        Assert.True(link.BottleneckDrops <= link.PacketsSent / 10, $"{link.BottleneckDrops} drops of {link.PacketsSent}");
    }

    [Test]
    public void ReliableDeliveryOneWayTrafficReportsTrueRoundTrip()
    {
        // A message in every update, and nothing coming back.
        var config = new NetConfig { ProtocolId = 1 };
        using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 }) { TickMs = 8 };
        link.Trickle(Ordered, size: 100, durationMs: 5000);
        Assert.True(link.RttMs >= 40 && link.RttMs <= 80, $"round trip {link.RttMs} ms for a real 40 ms");
    }

    [Test]
    public void ReliableDeliveryIdlePeersTimeEachOtherWithoutAckPingPong()
    {
        var config = new NetConfig { ProtocolId = 1 };
        using var link = new Link(config, new SimulatedNetworkOptions { LatencyMs = 20 }) { TickMs = 8 };
        link.Idle(20_000);
        // Per second and side: one keep-alive and one answer.
        Assert.True(link.PacketsSent <= 90, $"{link.PacketsSent} packets in 20 idle seconds");
        Assert.True(link.RttMs >= 40 && link.RttMs <= 80, $"sender round trip {link.RttMs} ms");
        Assert.True(link.PeerRttMs >= 40 && link.PeerRttMs <= 80, $"receiver round trip {link.PeerRttMs} ms");
    }

    [Test]
    public void ReliableDeliveryEventQueueCountsBytesAcrossArenaGrowth()
    {
        var queue = new EventQueue(1000, 4096);
        var payload = new byte[3000];
        for (int i = 0; i < 2; i++)
        {
            queue.Enqueue(new NetEvent(NetEventType.Message, default, 0, NetReason.None, queue.Store(payload)));
        }

        Assert.True(queue.IsSaturated, "6000 queued bytes exceed the 4096 threshold");
        while (queue.TryDequeue(out _)) { }
        queue.BeginBatch();
        Assert.False(queue.IsSaturated);
    }

    // The two ends disagree about MaxMessageSize, so one of them closes on the other's large message.
    private static void RunSizeMismatch(bool serverDetects)
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions { LatencyMs = 10 });
        IDatagramSocket server = net.CreateEndpoint(1, 1);
        using var rig = new ScRig(net, () => net.Advance(1), server, server.LocalAddress, () => net.CreateEndpoint());
        var config = new NetConfig { ProtocolId = HandshakeRig.ProtocolId, MaxMessageSize = serverDetects ? 4 << 20 : 4000 };
        NetClient client = rig.AddClient(config: config);
        Assert.True(client.Connect());
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected && rig.Server.Connections == 1));
        ConnectionId id = ScRig.FirstConnected(rig.DrainServer());
        ScRig.DrainClient(client);

        var message = new byte[serverDetects ? 2 << 20 : 100_000];
        Assert.True(serverDetects ? client.Send(Ordered, message) : rig.Server.Send(id, Ordered, message));
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Disconnected && rig.Server.Connections == 0, 500),
            "both ends must close well before the timeout");
        Assert.Equal(NetReason.ProtocolError, client.Reason);
        List<Ev> events = rig.DrainServer();
        Assert.True(events.Exists(e => e.Type == NetEventType.Disconnected && e.Reason == NetReason.ProtocolError));
    }

    private static void RunMatrix(int size, int count)
    {
        var failures = new List<string>();
        foreach (byte channel in new[] { Ordered, Unordered })
        {
            foreach (int jitter in new[] { 0, 5, 30 })
            {
                foreach (double loss in new[] { 0.0, 0.05, 0.2 })
                {
                    var config = new NetConfig { ProtocolId = 1, SendBudgetBytesPerSecond = 4 << 20 };
                    var network = new SimulatedNetworkOptions
                    {
                        LatencyMs = 30, JitterMs = jitter, Loss = loss, Duplicate = 0.05, Reorder = 0.05, Seed = 3,
                    };
                    using var link = new Link(config, network);
                    string? failure = link.TryTransfer(channel, size, count, deadlineMs: 30_000);
                    if (failure is not null) failures.Add($"[channel {channel}, jitter {jitter}, loss {loss}: {failure}]");
                }
            }
        }

        Assert.True(failures.Count == 0, $"{size} B: {failures.Count} of 18 cases: {string.Join(' ', failures)}");
    }

    /// <summary>Two connections over a simulated network; A sends, B receives.</summary>
    private sealed class Link : IDisposable, IMessageSink
    {
        private readonly SimulatedNetwork _net;
        private readonly Side _a;
        private readonly Side _b;
        private readonly byte[] _buffer = new byte[2048];
        private readonly List<int> _received = new();
        private readonly ChannelKind[] _kinds;
        private byte[] _expected = [];
        private string? _corrupt;

        public long BlockFirstMessageUntilMs;
        /// <summary>Both ends receive and update only this often, like a host with a fixed tick.</summary>
        public int TickMs = 1;
        /// <summary>Rate and queue of a router in front of the receiver; 0 means none.</summary>
        public int BottleneckBytesPerMs;
        public int BottleneckQueueBytes;
        public int BottleneckDrops;
        private readonly Queue<(long Due, byte[] Datagram)> _router = new();
        private double _routerFreeAt;
        private long _receivedBytes;

        public long Resends => _a.Connection.Stats.Resends;
        public double RttMs => _a.Connection.Stats.RttMs;
        public double PeerRttMs => _b.Connection.Stats.RttMs;
        public long PacketsSent => _a.Connection.Stats.PacketsSent + _b.Connection.Stats.PacketsSent;

        public void Idle(int durationMs)
        {
            for (int i = 0; i < durationMs; i++) Step();
        }

        /// <summary>Sends one message per update.</summary>
        public void Trickle(byte channel, int size, int durationMs)
        {
            _expected = new byte[size];
            var message = new byte[size];
            for (int i = 0; i < durationMs; i++)
            {
                if (i % TickMs == 0) Assert.True(_a.Connection.Send(channel, message));
                Step();
            }
        }

        /// <summary>Bytes per second delivered over ten seconds of a saturating stream, after two to settle.</summary>
        public double Throughput(byte channel, int size)
        {
            _expected = new byte[size];
            var message = new byte[size];
            long before = 0;
            int sent = 0;
            while (_net.NowMs < 12_000)
            {
                BinaryPrimitives.WriteInt32LittleEndian(message, sent);
                while (_a.Connection.Send(channel, message)) BinaryPrimitives.WriteInt32LittleEndian(message, ++sent);
                Step();
                if (_net.NowMs == 2000) before = _receivedBytes;
            }

            return (_receivedBytes - before) / 10.0;
        }

        public Link(NetConfig config, SimulatedNetworkOptions options)
        {
            _net = new SimulatedNetwork(options);
            _kinds = config.Channels;
            IDatagramSocket sa = _net.CreateEndpoint(1, 1);
            IDatagramSocket sb = _net.CreateEndpoint(2, 1);
            _a = new Side(this, config, sa, sb.LocalAddress, blocks: true);
            _b = new Side(this, config, sb, sa.LocalAddress, blocks: false);
        }

        public void Transfer(byte channel, int size, int count, int deadlineMs, string what)
        {
            string? failure = TryTransfer(channel, size, count, deadlineMs);
            Assert.True(failure is null, what + ": " + failure);
        }

        /// <summary>Returns null when every message arrived once, intact and, on the ordered channel, in order.</summary>
        public string? TryTransfer(byte channel, int size, int count, int deadlineMs)
        {
            _expected = new byte[size];
            for (int i = 0; i < size; i++) _expected[i] = (byte)(i * 31 + 7);
            var message = (byte[])_expected.Clone();
            int sent = 0;
            long quietUntil = long.MaxValue;
            while (_net.NowMs < deadlineMs && _net.NowMs < quietUntil)
            {
                while (sent < count)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(message, sent);
                    if (!_a.Connection.Send(channel, message)) break;
                    sent++;
                }

                Step();
                if (_a.Connection.State != ConnectionState.Connected || _b.Connection.State != ConnectionState.Connected)
                {
                    return $"closed ({_a.Connection.Reason}/{_b.Connection.Reason}) after {_received.Count} of {count}";
                }

                if (_received.Count >= count && quietUntil == long.MaxValue) quietUntil = _net.NowMs + 200;
            }

            if (_corrupt is not null) return _corrupt;
            if (_received.Count != count) return $"{_received.Count} of {count} arrived";
            var seen = new bool[count];
            for (int i = 0; i < count; i++)
            {
                int index = _received[i];
                if (seen[index]) return $"message {index} arrived twice";
                seen[index] = true;
                if (channel == Ordered && index != i) return $"message {index} arrived at position {i}";
            }

            return null;
        }

        public void OnMessage(byte channel, ReadOnlySpan<byte> payload)
        {
            if (payload.Length != _expected.Length || !payload[4..].SequenceEqual(_expected.AsSpan(4)))
            {
                _corrupt = "a message arrived damaged";
                return;
            }

            _receivedBytes += payload.Length;
            _received.Add(BinaryPrimitives.ReadInt32LittleEndian(payload));
        }

        public void Dispose()
        {
            _a.Connection.Dispose();
            _b.Connection.Dispose();
        }

        private void Step()
        {
            _net.Advance(1);
            while (_router.Count > 0 && _router.Peek().Due <= _net.NowMs) _a.Forward(_router.Dequeue().Datagram);
            if (_net.NowMs % TickMs != 0) return;
            _a.Receive(_buffer, _net.NowMs);
            _b.Receive(_buffer, _net.NowMs);
            _a.Connection.Update(_net.NowMs, _a);
            _b.Connection.Update(_net.NowMs, _b);
        }

        // True when the router took the datagram over (queued or dropped).
        private bool Route(ReadOnlySpan<byte> datagram)
        {
            if (BottleneckBytesPerMs == 0) return false;
            double start = Math.Max(_routerFreeAt, _net.NowMs);
            if ((start - _net.NowMs) * BottleneckBytesPerMs + datagram.Length > BottleneckQueueBytes)
            {
                BottleneckDrops++;
                return true;
            }

            _routerFreeAt = start + (double)datagram.Length / BottleneckBytesPerMs;
            _router.Enqueue(((long)Math.Ceiling(_routerFreeAt), datagram.ToArray()));
            return true;
        }

        private bool IsBlocked(ReadOnlySpan<byte> datagram)
        {
            if (_net.NowMs >= BlockFirstMessageUntilMs) return false;
            ReadOnlySpan<byte> body = datagram[PacketHeader.Size..];
            int pos = 0;
            while (FrameCodec.Parse(body, ref pos, _kinds, 1 << 24, out FrameHeader h, out _) == ParseStatus.Frame)
            {
                if (h.Seq == 0) return true;
            }

            return false;
        }

        private sealed class Side : IDatagramSink
        {
            private readonly Link _link;
            private readonly IDatagramSocket _socket;
            private readonly NetAddress _peer;
            private readonly bool _blocks;

            public Side(Link link, NetConfig config, IDatagramSocket socket, NetAddress peer, bool blocks)
            {
                _link = link;
                _socket = socket;
                _peer = peer;
                _blocks = blocks;
                Connection = new TransportConnection(config, Token, new NullPacketProtector(), new NullPacketProtector(), 0);
            }

            public TransportConnection Connection { get; }

            public void Receive(byte[] buffer, long now)
            {
                int n;
                while ((n = _socket.Receive(buffer, out _)) >= 0) Connection.OnDatagram(buffer.AsSpan(0, n), now, _link, this);
            }

            public void Send(ReadOnlySpan<byte> datagram)
            {
                if (_blocks && (_link.IsBlocked(datagram) || _link.Route(datagram))) return;
                Forward(datagram);
            }

            public void Forward(ReadOnlySpan<byte> datagram) => _socket.Send(datagram, _peer);
        }
    }

    /// <summary>One connection fed with hand-built packets.</summary>
    private sealed class HostilePeer : IDisposable, IMessageSink, IDatagramSink
    {
        private readonly byte[] _datagram = new byte[1200];
        private uint _packet;

        public HostilePeer(NetConfig config) =>
            Connection = new TransportConnection(config, Token, new NullPacketProtector(), new NullPacketProtector(), 0);

        public TransportConnection Connection { get; }

        public int Delivered { get; private set; }

        public List<byte[]>? Sent { get; init; }

        public void Message(byte channel, ushort seq, int length) =>
            Frame(new FrameHeader { Channel = channel, Reliable = true, Seq = seq, Count = 1 }, length);

        public void Fragment(byte channel, ushort seq, ushort index, ushort count, int length) =>
            Frame(new FrameHeader { Channel = channel, Reliable = true, Fragment = true, Seq = seq, Group = seq, Index = index, Count = count }, length);

        public void Raw(ReadOnlySpan<byte> body)
        {
            PacketHeader.Write(_datagram, PacketHeader.TypeData, Token, ++_packet, 0, 0);
            body.CopyTo(_datagram.AsSpan(PacketHeader.Size));
            Connection.OnDatagram(_datagram.AsSpan(0, PacketHeader.Size + body.Length), 1, this);
        }

        public void Update(long now) => Connection.Update(now, this);

        public void AssertClosed(string what)
        {
            Update(1);
            Assert.True(Connection.State == ConnectionState.Disconnected && Connection.Reason == NetReason.ProtocolError,
                $"{what}: expected a protocol error, is {Connection.State}/{Connection.Reason}");
        }

        public void OnMessage(byte channel, ReadOnlySpan<byte> payload) => Delivered++;

        public void Send(ReadOnlySpan<byte> datagram) => Sent?.Add(datagram.ToArray());

        public void Dispose() => Connection.Dispose();

        private void Frame(in FrameHeader header, int length)
        {
            Span<byte> body = stackalloc byte[1100];
            int offset = 0;
            Assert.True(FrameCodec.TryWrite(body, ref offset, header, new byte[length]));
            Raw(body[..offset]);
        }
    }
}
