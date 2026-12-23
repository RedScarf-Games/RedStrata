using System;
using System.Buffers;

namespace RedStrata.Net.Transport;

// Sender side of one channel.
//
// API:
//   bool Enqueue(ReadOnlySpan<byte> payload)
//       Copies the message into pooled storage. Returns false when the channel is disposed,
//       the message exceeds MaxMessageSize, an unreliable message exceeds one frame payload
//       (unreliable messages are never fragmented and are dropped), the 256-slot ring is full,
//       or the queued-byte budget would be exceeded. Ring slots and bytes are freed only when
//       the oldest message is finished, so a receiver never has to hold more than 256
//       consecutive messages or the byte budget. ReceiveChannel relies on this.
//   void WriteFrames(ulong packetSeq, Span<byte> body, ref int offset, long nowMs, int rtoMs)
//       Appends frames to a packet body: new frames oldest-first, then due resends (reliable
//       only, fragment not yet acked and last sent at least rtoMs ago). Every reliable frame
//       written is recorded against packetSeq. Stops at the first frame that does not fit.
//   void OnPacketAcked(ulong packetSeq)
//       Marks the reliable frames sent in that packet as acknowledged; a message is released
//       once all of its fragments are acknowledged.
//
// Unreliable messages are finished as soon as their single frame is written.
// Frame layout is defined by FrameCodec.
internal sealed class SendChannel : IDisposable
{
    /// <summary>Messages the send window holds; also the bound on what a receiver keeps.</summary>
    internal const int RingSize = 256;
    private const int Mask = RingSize - 1;
    private const long NeverSent = -1;
    private const long Acked = long.MinValue;

    private struct Msg
    {
        public ulong Id;
        public ushort Seq;
        public byte[]? Data;
        public long[]? Meta;
        public int Length;
        public int FragCount;
        public int NextNew;
        public int Outstanding;
    }

    private readonly bool _reliable;
    private readonly byte _channel;
    private readonly int _maxMessageSize;
    private readonly int _fragPayload;
    private readonly int _maxQueuedBytes;
    private readonly Msg[] _ring = new Msg[RingSize];
    private readonly SentPacketLog _log = new SentPacketLog();
    private ulong _headId;
    private ulong _nextId;
    private int _queuedBytes;
    private bool _disposed;

    /// <summary>Creates a sender for one channel.</summary>
    /// <param name="kind">Delivery kind of the channel.</param>
    /// <param name="channelIndex">Channel number written into each frame.</param>
    /// <param name="maxMessageSize">Largest accepted message in bytes.</param>
    /// <param name="maxFragmentPayload">Payload bytes per frame (at least 64).</param>
    /// <param name="maxQueuedBytes">Budget for bytes held in queued messages.</param>
    public SendChannel(ChannelKind kind, byte channelIndex, int maxMessageSize, int maxFragmentPayload, int maxQueuedBytes)
    {
        if (maxFragmentPayload < FrameCodec.MinFragmentBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFragmentPayload));
        }
        if (maxMessageSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMessageSize));
        }
        _reliable = FrameCodec.IsReliable(kind);
        _channel = channelIndex;
        _maxMessageSize = maxMessageSize;
        _fragPayload = maxFragmentPayload;
        _maxQueuedBytes = maxQueuedBytes;
    }

    /// <summary>Byte budget of the send window, and of what the receiver keeps, per channel.</summary>
    public static int WindowBytes(int maxMessageSize) => 2 * maxMessageSize;

    /// <summary>Bytes counted against the budget: every message from the oldest unfinished one on.</summary>
    public int QueuedBytes => _queuedBytes;

    /// <summary>Number of reliable fragments retransmitted so far (used for Karn-safe RTT sampling).</summary>
    public int ResendCount { get; private set; }

    /// <summary>Messages not yet finished (queued or awaiting acknowledgement).</summary>
    public int PendingMessages => (int)(_nextId - _headId);

    /// <summary>Queues a message. Returns false when it cannot be accepted (see class comment).</summary>
    public bool Enqueue(ReadOnlySpan<byte> payload)
    {
        int len = payload.Length;
        if (_disposed || len > _maxMessageSize)
        {
            return false;
        }
        if (!_reliable && len > _fragPayload)
        {
            return false;
        }
        int fragCount = _reliable && len > _fragPayload ? (len + _fragPayload - 1) / _fragPayload : 1;
        if (fragCount > ushort.MaxValue || PendingMessages >= RingSize || _queuedBytes + len > _maxQueuedBytes)
        {
            return false;
        }

        ulong id = _nextId;
        ref Msg m = ref _ring[Slot(id)];
        byte[] data = ArrayPool<byte>.Shared.Rent(Math.Max(len, 1));
        payload.CopyTo(data);
        m.Id = id;
        m.Seq = unchecked((ushort)id);
        m.Data = data;
        m.Length = len;
        m.FragCount = fragCount;
        m.NextNew = 0;
        m.Outstanding = _reliable ? fragCount : 0;
        m.Meta = null;
        if (_reliable)
        {
            long[] meta = ArrayPool<long>.Shared.Rent(fragCount);
            for (int i = 0; i < fragCount; i++)
            {
                meta[i] = NeverSent;
            }
            m.Meta = meta;
        }
        _queuedBytes += len;
        _nextId++;
        return true;
    }

    /// <summary>Appends new and due-resend frames to a packet body (see class comment).</summary>
    public void WriteFrames(ulong packetSeq, Span<byte> body, ref int offset, long nowMs, int rtoMs)
    {
        if (_disposed)
        {
            return;
        }
        PopDone();
        for (ulong id = _headId; id != _nextId; id++)
        {
            ref Msg m = ref _ring[Slot(id)];
            if (m.Data == null)
            {
                continue;
            }
            while (m.NextNew < m.FragCount)
            {
                if (!WriteFragment(body, ref offset, id, ref m, m.NextNew, packetSeq, nowMs))
                {
                    PopDone();
                    return;
                }
                m.NextNew++;
            }
            if (!_reliable)
            {
                Finish(ref m);
            }
        }
        if (_reliable)
        {
            ResendDue(body, ref offset, packetSeq, nowMs, rtoMs);
        }
        PopDone();
    }

    /// <summary>Releases reliable frames carried by an acknowledged packet.</summary>
    public void OnPacketAcked(ulong packetSeq)
    {
        if (_disposed || !_reliable)
        {
            return;
        }
        while (_log.TryTake(packetSeq, out ulong id, out int frag))
        {
            ref Msg m = ref _ring[Slot(id)];
            if (m.Data == null || m.Id != id)
            {
                continue;
            }
            long[] meta = m.Meta!;
            if (meta[frag] == Acked)
            {
                continue;
            }
            meta[frag] = Acked;
            if (--m.Outstanding == 0)
            {
                Finish(ref m);
            }
        }
        PopDone();
    }

    /// <summary>Releases all pooled storage. Queued messages are dropped.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        for (ulong id = _headId; id != _nextId; id++)
        {
            ref Msg m = ref _ring[Slot(id)];
            if (m.Data != null)
            {
                Finish(ref m);
            }
        }
        _headId = _nextId;
        _queuedBytes = 0;
        _disposed = true;
    }

    private void ResendDue(Span<byte> body, ref int offset, ulong packetSeq, long nowMs, int rtoMs)
    {
        for (ulong id = _headId; id != _nextId; id++)
        {
            ref Msg m = ref _ring[Slot(id)];
            if (m.Data == null || m.Outstanding == 0)
            {
                continue;
            }
            long[] meta = m.Meta!;
            for (int i = 0; i < m.NextNew; i++)
            {
                long last = meta[i];
                if (last == Acked || nowMs - last < rtoMs)
                {
                    continue;
                }
                if (!WriteFragment(body, ref offset, id, ref m, i, packetSeq, nowMs))
                {
                    return;
                }
                ResendCount++;
            }
        }
    }

    private bool WriteFragment(Span<byte> body, ref int offset, ulong id, ref Msg m, int index, ulong packetSeq, long nowMs)
    {
        bool fragmented = m.FragCount > 1;
        int start = fragmented ? index * _fragPayload : 0;
        int plen = fragmented ? Math.Min(_fragPayload, m.Length - start) : m.Length;
        var h = new FrameHeader
        {
            Channel = _channel,
            Reliable = _reliable,
            Fragment = fragmented,
            Seq = m.Seq,
            Group = m.Seq,
            Index = (ushort)index,
            Count = (ushort)m.FragCount,
            Length = plen,
        };
        if (!FrameCodec.TryWrite(body, ref offset, in h, m.Data!.AsSpan(start, plen)))
        {
            return false;
        }
        if (_reliable)
        {
            m.Meta![index] = nowMs;
            _log.Add(packetSeq, id, index);
        }
        return true;
    }

    private void PopDone()
    {
        while (_headId != _nextId && _ring[Slot(_headId)].Data == null)
        {
            _queuedBytes -= _ring[Slot(_headId)].Length;
            _headId++;
        }
    }

    private void Finish(ref Msg m)
    {
        ArrayPool<byte>.Shared.Return(m.Data!);
        if (m.Meta != null)
        {
            ArrayPool<long>.Shared.Return(m.Meta);
        }
        m.Data = null;
        m.Meta = null;
    }

    private static int Slot(ulong id) => (int)(id & (ulong)Mask);
}
