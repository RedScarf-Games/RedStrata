using System;
using System.Buffers;

namespace RedStrata.Net.Transport;

/// <summary>Receives reassembled messages for a channel. Implemented by the connection layer.</summary>
internal interface IMessageSink
{
    /// <summary>Called once per delivered message. The payload span is valid only during the call.</summary>
    void OnMessage(byte channel, ReadOnlySpan<byte> payload);
}

/// <summary>
/// Sliding duplicate window over u16 sequence numbers. Tracks the last 1024 values
/// (relative to the highest accepted one) so duplicates are rejected without allocation.
/// </summary>
internal sealed class SeqWindow
{
    /// <summary>Window size in messages.</summary>
    public const int Size = 1024;
    private const int Mask = Size - 1;

    private readonly bool[] _seen = new bool[Size];
    private long _high = -1;

    /// <summary>How far <paramref name="seq"/> lies above the highest accepted value (negative or zero: not above).</summary>
    public long Ahead(ushort seq) => FrameCodec.Reconstruct(seq, _high) - _high;

    /// <summary>Returns true when <paramref name="seq"/> has not been accepted and is still inside the window. Does not mutate.</summary>
    public bool Fresh(ushort seq)
    {
        long v = FrameCodec.Reconstruct(seq, _high);
        if (v > _high) return true;
        if (_high - v >= Size) return false;
        return !_seen[(int)(v & Mask)];
    }

    /// <summary>Marks <paramref name="seq"/> as accepted. Returns false for duplicates or values too old to track.</summary>
    public bool Accept(ushort seq)
    {
        long v = FrameCodec.Reconstruct(seq, _high);
        if (v > _high)
        {
            long start = Math.Max(_high + 1, v - Size + 1);
            int count = (int)(v - start + 1);
            int first = (int)(start & Mask);
            int beforeWrap = Math.Min(count, Size - first);
            Array.Clear(_seen, first, beforeWrap);
            Array.Clear(_seen, 0, count - beforeWrap);
            _seen[(int)(v & Mask)] = true;
            _high = v;
            return true;
        }
        if (_high - v >= Size) return false;
        int slot = (int)(v & Mask);
        if (_seen[slot]) return false;
        _seen[slot] = true;
        return true;
    }
}

/// <summary>
/// Receive side of one channel. Applies the delivery rule of its <see cref="ChannelKind"/>:
/// unreliable kinds deduplicate, sequenced delivers only newer messages, unordered delivers each
/// message once, ordered buffers out-of-order messages and delivers in sequence.
/// A reliable channel never discards a payload it has taken: the packet that carried it is
/// acknowledged. A peer that sends more than an honest sender's window can hold is reported
/// by <see cref="OnFrame"/> so that the connection is closed instead.
/// </summary>
internal sealed class ReceiveChannel : IDisposable
{
    /// <summary>Maximum out-of-order messages buffered by an ordered channel: the sender's window.</summary>
    public const int PendingCapacity = SendChannel.RingSize;
    private const int PendingMask = PendingCapacity - 1;

    private readonly ChannelKind _kind;
    private readonly byte _channel;
    private readonly long _maxHeldBytes;
    private readonly Reassembler _reassembler;
    private readonly SeqWindow _window = new SeqWindow();
    private readonly byte[]?[] _pending = new byte[PendingCapacity][];
    private readonly int[] _pendingLen = new int[PendingCapacity];
    private long _last = -1;
    private long _nextExpected;
    private int _pendingBytes;
    private bool _disposed;

    /// <summary>Creates the receive side for one channel.</summary>
    /// <param name="kind">Delivery semantics.</param>
    /// <param name="channelIndex">Channel index written into delivered messages.</param>
    /// <param name="maxMessageSize">Largest accepted message; bounds reassembly and ordered buffering.</param>
    public ReceiveChannel(ChannelKind kind, byte channelIndex, int maxMessageSize)
    {
        if (maxMessageSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxMessageSize));
        _kind = kind;
        _channel = channelIndex;
        _maxHeldBytes = SendChannel.WindowBytes(maxMessageSize);
        _reassembler = new Reassembler(maxMessageSize, _maxHeldBytes);
    }

    /// <summary>Bytes currently buffered out of order (ordered channels only).</summary>
    public int PendingBytes => _pendingBytes;

    /// <summary>
    /// Processes one validated frame. Malformed frames must be rejected by <see cref="FrameCodec.Parse"/>
    /// before reaching this method. Delivers zero or more messages to <paramref name="sink"/>.
    /// Returns false when a reliable frame breaks the sender's window: it was not kept, so the
    /// connection must be closed.
    /// </summary>
    public bool OnFrame(in FrameHeader h, ReadOnlySpan<byte> payload, IMessageSink sink)
    {
        if (_disposed) return true;
        if (_kind == ChannelKind.ReliableOrdered)
        {
            long v = FrameCodec.Reconstruct(h.Seq, _nextExpected);
            if (v < _nextExpected) return true;
            if (v - _nextExpected >= PendingCapacity) return false;
            if (_pending[(int)(v & PendingMask)] != null) return true;
        }
        // Every message below the sender's window has arrived, so an honest one is never further ahead.
        if (_kind == ChannelKind.ReliableUnordered && _window.Ahead(h.Seq) > SendChannel.RingSize) return false;
        if (!h.Fragment) return Deliver(h.Seq, payload, sink);
        if (_kind == ChannelKind.ReliableUnordered && !_window.Fresh(h.Seq)) return true;
        if (!_reassembler.Add(h.Seq, h.Index, h.Count, payload, _pendingBytes, out byte[]? message, out int length)) return false;
        if (message == null) return true;
        try
        {
            return Deliver(h.Seq, new ReadOnlySpan<byte>(message, 0, length), sink);
        }
        finally
        {
            _reassembler.Release(message);
        }
    }

    /// <summary>Releases buffered state. Subsequent frames are ignored.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (int i = 0; i < PendingCapacity; i++)
        {
            byte[]? b = _pending[i];
            if (b == null) continue;
            _pending[i] = null;
            ArrayPool<byte>.Shared.Return(b);
        }
        _pendingBytes = 0;
        _reassembler.Clear();
    }

    private bool Deliver(ushort seq, ReadOnlySpan<byte> payload, IMessageSink sink)
    {
        switch (_kind)
        {
            case ChannelKind.UnreliableSequenced:
            {
                long v = FrameCodec.Reconstruct(seq, _last);
                if (v <= _last) return true;
                _last = v;
                sink.OnMessage(_channel, payload);
                return true;
            }
            case ChannelKind.ReliableOrdered:
                return DeliverOrdered(seq, payload, sink);
            default:
                if (_window.Accept(seq)) sink.OnMessage(_channel, payload);
                return true;
        }
    }

    // OnFrame has already rejected old, far-ahead and duplicate sequence numbers.
    private bool DeliverOrdered(ushort seq, ReadOnlySpan<byte> payload, IMessageSink sink)
    {
        long v = FrameCodec.Reconstruct(seq, _nextExpected);
        if (v == _nextExpected)
        {
            _nextExpected++;
            sink.OnMessage(_channel, payload);
            DrainPending(sink);
            return true;
        }
        if (_pendingBytes + _reassembler.InFlightBytes + payload.Length > _maxHeldBytes) return false;
        int slot = (int)(v & PendingMask);
        byte[] copy = ArrayPool<byte>.Shared.Rent(Math.Max(payload.Length, 1));
        payload.CopyTo(copy);
        _pending[slot] = copy;
        _pendingLen[slot] = payload.Length;
        _pendingBytes += payload.Length;
        return true;
    }

    private void DrainPending(IMessageSink sink)
    {
        while (true)
        {
            int slot = (int)(_nextExpected & PendingMask);
            byte[]? b = _pending[slot];
            if (b == null) return;
            int len = _pendingLen[slot];
            _pending[slot] = null;
            _pendingBytes -= len;
            _nextExpected++;
            try
            {
                sink.OnMessage(_channel, new ReadOnlySpan<byte>(b, 0, len));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(b);
            }
        }
    }
}
