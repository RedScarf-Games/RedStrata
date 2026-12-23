using System;

namespace RedStrata.Net.Transport;

/// <summary>Lifecycle state of a <see cref="TransportConnection"/>.</summary>
public enum ConnectionState : byte
{
    /// <summary>Exchanging packets.</summary>
    Connected,

    /// <summary>Closed by timeout, graceful disconnect, or a local call to Disconnect.</summary>
    Disconnected,
}

/// <summary>Receives outgoing datagrams produced by a connection.</summary>
public interface IDatagramSink
{
    /// <summary>Transmits one datagram. The span is only valid during the call.</summary>
    void Send(ReadOnlySpan<byte> datagram);
}

/// <summary>
/// One reliable/unreliable transport session over an authenticated packet protector.
/// Single-threaded: call Send, Update and OnDatagram from the owning network thread.
/// </summary>
public sealed class TransportConnection : IDisposable
{
    private const int Window = 1024;
    private const int WindowMask = Window - 1;
    private const int MaxIterations = 64;
    private const int DisconnectRepeats = 3;

    private const int MaxPacketsPerUpdate = 256;

    // An ack covers 33 packets. Data arriving in every update keeps restarting the ack delay,
    // so this many unacknowledged packets force one, as does this much time.
    private const int MaxUnackedPackets = 16;
    private const int MaxAckDelayMs = 25;

    // A packet this far behind the newest acknowledged one can no longer be acknowledged.
    private const int AckSpan = 33;

    private readonly NetConfig _config;
    private readonly ulong _token;
    private readonly IPacketProtector _send;
    private readonly IPacketProtector _recv;
    private readonly ChannelKind[] _kinds;
    private readonly SendChannel[] _sendCh;
    private readonly ReceiveChannel[] _receive;
    private readonly byte[] _plain;
    private readonly byte[] _wire;
    private readonly long[] _sentAt = new long[Window];
    private readonly bool[] _sentRetx = new bool[Window];

    // Data packets and keep-alives expect an acknowledgement and are timed. A pure ack does not:
    // the peer answers it only when it next has something to say.
    private readonly bool[] _sentExpectsAck = new bool[Window];
    private readonly RttEstimator _rtt = new();
    private readonly SendBudget _budget;
    private AckTracker _acks;
    private ConnectionStats _stats;
    private ulong _sendSeq;
    private ulong _unresolved = 1;
    private bool _ackPending;
    private int _ackWait;
    private int _unacked;
    private long _ackSinceMs;
    private long _lastProbeMs;
    private long _lastAnswerMs;
    private bool _closeUnsent;
    private long _lastRecvMs;
    private ConnectionState _state = ConnectionState.Connected;
    private NetReason _reason = NetReason.None;

    /// <summary>Creates a connection from a completed handshake.</summary>
    public TransportConnection(NetConfig config, HandshakeSession session, long nowMs)
        : this(config, session.SessionToken, session.SendProtector, session.ReceiveProtector, nowMs)
    {
    }

    /// <summary>
    /// Core constructor. Allocates all buffers up front. The plaintext budget per packet is
    /// Mtu - 21 - protector overhead, and each fragment reserves 14 bytes of frame header.
    /// </summary>
    public TransportConnection(NetConfig config, ulong token, IPacketProtector send, IPacketProtector recv, long nowMs)
    {
        _config = config;
        _token = token;
        _send = send;
        _recv = recv;
        _kinds = config.Channels;
        int plainCap = config.Mtu - PacketHeader.Size - send.Overhead;
        _plain = new byte[plainCap];
        _wire = new byte[config.Mtu];
        int fragPayload = plainCap - FrameCodec.MaxHeaderSize;
        int maxQueued = SendChannel.WindowBytes(config.MaxMessageSize);
        _sendCh = new SendChannel[_kinds.Length];
        _receive = new ReceiveChannel[_kinds.Length];
        for (int i = 0; i < _kinds.Length; i++)
        {
            _sendCh[i] = new SendChannel(_kinds[i], (byte)i, config.MaxMessageSize, fragPayload, maxQueued);
            _receive[i] = new ReceiveChannel(_kinds[i], (byte)i, config.MaxMessageSize);
        }
        for (int i = 0; i < Window; i++)
        {
            _sentAt[i] = -1;
        }
        _budget = new SendBudget(config.SendBudgetBytesPerSecond, config.Mtu);
        _acks = new AckTracker();
        _lastProbeMs = nowMs;
        _lastAnswerMs = nowMs - config.KeepAliveMs;
        _lastRecvMs = nowMs;
    }

    /// <summary>Current lifecycle state.</summary>
    public ConnectionState State => _state;

    /// <summary>Why the connection closed (None while connected).</summary>
    public NetReason Reason => _reason;

    /// <summary>Snapshot of counters and timing.</summary>
    public ConnectionStats Stats
    {
        get
        {
            ConnectionStats s = _stats;
            long resends = 0;
            for (int i = 0; i < _sendCh.Length; i++)
            {
                resends += _sendCh[i].ResendCount;
            }
            s.Resends = resends;
            s.RttMs = _rtt.SmoothedMs;
            s.RtoMs = _rtt.RtoMs;
            s.LossEstimate = s.PacketsSent > 0 ? (double)resends / s.PacketsSent : 0.0;
            return s;
        }
    }

    /// <summary>Queues a message on a channel. Returns false if closed, the channel is invalid, or the queue is full.</summary>
    public bool Send(byte channel, ReadOnlySpan<byte> msg)
    {
        if (_state != ConnectionState.Connected || channel >= _sendCh.Length)
        {
            return false;
        }
        return _sendCh[channel].Enqueue(msg);
    }

    /// <summary>Builds and transmits due packets (data, acks, keep-alives) and runs timeouts.</summary>
    public void Update(long nowMs, IDatagramSink sink)
    {
        if (_state != ConnectionState.Connected)
        {
            SendPendingClose(nowMs, sink);
            return;
        }
        if (nowMs - _lastRecvMs >= _config.TimeoutMs)
        {
            Close(NetReason.Timeout);
            return;
        }
        _budget.Refill(nowMs);
        if (_ackPending)
        {
            _ackWait++;
        }
        int rto = _rtt.RtoMs;
        // The byte budget bounds a limited connection; the packet count must not cap it first.
        int maxPackets = _budget.Unlimited ? MaxIterations : MaxPacketsPerUpdate;
        for (int iter = 0; iter < maxPackets; iter++)
        {
            if (!_budget.CanSpend(_config.Mtu))
            {
                break;
            }
            ulong packetSeq = _sendSeq + 1;
            long resendsBefore = ResendTotal();
            int offset = 0;
            for (int i = 0; i < _sendCh.Length; i++)
            {
                _sendCh[i].WriteFrames(packetSeq, _plain, ref offset, nowMs, rto);
            }
            bool retx = ResendTotal() > resendsBefore;
            bool keepAlive = nowMs - _lastProbeMs >= _config.KeepAliveMs;
            // A keep-alive must not be the first to acknowledge data, or the peer would not answer it.
            bool ackDue = _ackPending && (_ackWait > 1 || _unacked >= MaxUnackedPackets
                || nowMs - _ackSinceMs >= MaxAckDelayMs || keepAlive);
            if (offset == 0 && !ackDue && !keepAlive)
            {
                break;
            }
            bool expectsAck = offset > 0 || !ackDue;
            if (!SendData(packetSeq, offset, retx, expectsAck, nowMs, sink))
            {
                break;
            }
        }
    }

    /// <summary>Processes one received datagram. Returns true if it was authenticated and accepted.</summary>
    /// <param name="datagram">The datagram as received.</param>
    /// <param name="nowMs">Current time.</param>
    /// <param name="sink">Receives completed messages.</param>
    /// <param name="reply">
    /// When given, an acknowledgement is sent at once if many packets are waiting for one, so that a
    /// receiver that is updated rarely does not let them fall out of the ack window.
    /// </param>
    internal bool OnDatagram(ReadOnlySpan<byte> datagram, long nowMs, IMessageSink sink, IDatagramSink? reply = null)
    {
        if (_state != ConnectionState.Connected)
        {
            return false;
        }
        if (datagram.Length < PacketHeader.Size + _recv.Overhead || datagram.Length > _config.Mtu)
        {
            _stats.DroppedBad++;
            return false;
        }
        if (!PacketHeader.TryRead(datagram, out byte type, out ulong token, out uint seq32, out uint ack, out uint ackBits)
            || token != _token
            || (type != PacketHeader.TypeData && type != PacketHeader.TypeDisconnect))
        {
            _stats.DroppedBad++;
            return false;
        }
        ulong seq = PacketHeader.Reconstruct(seq32, _acks.Highest);
        if (seq == 0)
        {
            _stats.DroppedBad++;
            return false;
        }
        if (_acks.Contains(seq))
        {
            _stats.DroppedReplay++;
            return false;
        }
        if (!_recv.Open(seq, datagram[..PacketHeader.Size], datagram[PacketHeader.Size..], _plain, out int written))
        {
            _stats.DroppedAuth++;
            return false;
        }
        if (!_acks.Record(seq))
        {
            _stats.DroppedReplay++;
            return false;
        }
        _lastRecvMs = nowMs;
        _stats.LastReceiveMs = nowMs;
        _stats.PacketsReceived++;
        _stats.BytesReceived += datagram.Length;

        if (type == PacketHeader.TypeDisconnect)
        {
            if (written < 1)
            {
                _stats.DroppedBad++;
                return false;
            }
            _state = ConnectionState.Disconnected;
            _reason = (NetReason)_plain[0];
            return true;
        }

        bool newlyAcked = ProcessAcks(ack, ackBits, nowMs);
        if (written > 0)
        {
            AckLater(nowMs);
            _unacked++;
        }
        else if (!newlyAcked && seq == _acks.Highest && nowMs - _lastAnswerMs >= _config.KeepAliveMs / 2)
        {
            // An empty packet that acknowledges nothing new is the peer's keep-alive: answer it so
            // that it can time the round trip. The limit rules out two ends answering each other.
            _lastAnswerMs = nowMs;
            AckLater(nowMs);
        }
        ParseFrames(written, sink);
        if (reply is not null && _state == ConnectionState.Connected && _unacked >= MaxUnackedPackets)
        {
            SendData(_sendSeq + 1, 0, retx: false, expectsAck: false, nowMs, reply);
        }
        return true;
    }

    /// <summary>Closes the connection and sends the reason three times so it survives loss.</summary>
    public void Disconnect(NetReason reason, long nowMs, IDatagramSink sink)
    {
        if (_state != ConnectionState.Connected)
        {
            SendPendingClose(nowMs, sink);
            return;
        }
        _state = ConnectionState.Disconnected;
        _reason = reason;
        SendClose(nowMs, sink);
    }

    // A connection closed while processing a datagram has no sink there; the next call tells the peer.
    private void SendPendingClose(long nowMs, IDatagramSink sink)
    {
        if (!_closeUnsent)
        {
            return;
        }
        _closeUnsent = false;
        SendClose(nowMs, sink);
    }

    private void SendClose(long nowMs, IDatagramSink sink)
    {
        _plain[0] = (byte)_reason;
        for (int i = 0; i < DisconnectRepeats; i++)
        {
            ulong packetSeq = _sendSeq + 1;
            int wireLen = Seal(PacketHeader.TypeDisconnect, packetSeq, 1);
            if (wireLen < 0)
            {
                return;
            }
            _sendSeq = packetSeq;
            Transmit(wireLen, sink, nowMs);
        }
    }

    /// <summary>Releases channel resources.</summary>
    public void Dispose()
    {
        for (int i = 0; i < _sendCh.Length; i++)
        {
            _sendCh[i].Dispose();
            _receive[i].Dispose();
        }
    }

    private void Close(NetReason reason)
    {
        _state = ConnectionState.Disconnected;
        _reason = reason;
        // A silent peer is not told about a timeout.
        _closeUnsent = reason != NetReason.Timeout;
    }

    private void AckLater(long nowMs)
    {
        if (!_ackPending)
        {
            _ackPending = true;
            _ackSinceMs = nowMs;
        }
        _ackWait = 0;
    }

    private bool SendData(ulong packetSeq, int plainLen, bool retx, bool expectsAck, long nowMs, IDatagramSink sink)
    {
        int wireLen = Seal(PacketHeader.TypeData, packetSeq, plainLen);
        if (wireLen < 0)
        {
            return false;
        }
        _sendSeq = packetSeq;
        int slot = (int)(packetSeq & WindowMask);
        _sentAt[slot] = nowMs;
        _sentRetx[slot] = retx;
        _sentExpectsAck[slot] = expectsAck;
        if (expectsAck)
        {
            _lastProbeMs = nowMs;
        }
        Transmit(wireLen, sink, nowMs);
        return true;
    }

    /// <summary>Writes the header and seals the first <paramref name="plainLen"/> bytes of _plain into _wire. Returns wire length or -1.</summary>
    private int Seal(byte type, ulong packetSeq, int plainLen)
    {
        ulong ack = _acks.HasAny ? _acks.Ack : 0UL;
        PacketHeader.Write(_wire.AsSpan(0, PacketHeader.Size), type, _token, (uint)packetSeq, (uint)ack, _acks.AckBits);
        if (!_send.Seal(packetSeq, _wire.AsSpan(0, PacketHeader.Size), _plain.AsSpan(0, plainLen), _wire.AsSpan(PacketHeader.Size), out int written))
        {
            return -1;
        }
        return PacketHeader.Size + written;
    }

    private void Transmit(int wireLen, IDatagramSink sink, long nowMs)
    {
        sink.Send(_wire.AsSpan(0, wireLen));
        _stats.PacketsSent++;
        _stats.BytesSent += wireLen;
        _budget.Spend(wireLen);
        _ackPending = false;
        _ackWait = 0;
        _unacked = 0;
    }

    /// <summary>Returns true when a packet that expected an acknowledgement got its first one.</summary>
    private bool ProcessAcks(uint ack, uint ackBits, long nowMs)
    {
        ulong ackSeq = PacketHeader.Reconstruct(ack, _sendSeq);
        bool newlyAcked = AckOne(ackSeq, nowMs);
        for (int i = 0; i < 32; i++)
        {
            if (((ackBits >> i) & 1) == 0 || ackSeq < (ulong)(i + 1))
            {
                continue;
            }
            newlyAcked |= AckOne(ackSeq - (ulong)(i + 1), nowMs);
        }
        ResolvePackets(ackSeq);
        return newlyAcked;
    }

    // Tells the send budget which packets arrived and which were lost.
    private void ResolvePackets(ulong ackSeq)
    {
        if (_budget.Unlimited || ackSeq > _sendSeq)
        {
            return;
        }
        if (_sendSeq - _unresolved >= Window && _sendSeq >= _unresolved)
        {
            _unresolved = _sendSeq - Window + 1;
        }
        for (; _unresolved + AckSpan <= ackSeq; _unresolved++)
        {
            _budget.OnPacketResolved(_unresolved, _sentAt[(int)(_unresolved & WindowMask)] >= 0, _sendSeq);
        }
    }

    private bool AckOne(ulong seq, long nowMs)
    {
        if (seq < 1 || seq > _sendSeq || _sendSeq - seq >= Window)
        {
            return false;
        }
        int slot = (int)(seq & WindowMask);
        if (_sentAt[slot] < 0)
        {
            return false;
        }
        bool expected = _sentExpectsAck[slot];
        if (expected && !_sentRetx[slot])
        {
            _rtt.Sample(nowMs - _sentAt[slot]);
        }
        _sentAt[slot] = -1;
        for (int i = 0; i < _sendCh.Length; i++)
        {
            _sendCh[i].OnPacketAcked(seq);
        }
        return expected;
    }

    // The packet is already recorded as received, so every reliable frame must be kept. A packet
    // that cannot be honoured closes the connection; the peer is told why by the next Update.
    private void ParseFrames(int length, IMessageSink sink)
    {
        ReadOnlySpan<byte> body = _plain.AsSpan(0, length);
        int pos = 0;
        while (true)
        {
            ParseStatus status = FrameCodec.Parse(body, ref pos, _kinds, _config.MaxMessageSize, out FrameHeader h, out ReadOnlySpan<byte> payload);
            if (status == ParseStatus.End)
            {
                return;
            }
            if (status == ParseStatus.Malformed)
            {
                _stats.DroppedBad++;
                Close(NetReason.ProtocolError);
                return;
            }
            if (!_receive[h.Channel].OnFrame(h, payload, sink))
            {
                _stats.DroppedBad++;
                Close(NetReason.ProtocolError);
                return;
            }
        }
    }

    private long ResendTotal()
    {
        long total = 0;
        for (int i = 0; i < _sendCh.Length; i++)
        {
            total += _sendCh[i].ResendCount;
        }
        return total;
    }
}
