using System;

namespace RedStrata.Net;

/// <summary>
/// FIFO of <see cref="NetEvent"/> plus an arena holding message payloads.
/// The arena is reused only at the start of an update when the queue is empty, so payloads
/// returned by Poll stay valid until the next Update. Growth allocates a new array; payloads
/// already handed out keep the old array alive, so growth never invalidates them.
/// </summary>
/// <remarks>
/// Bounded by backpressure: hosts check <see cref="IsSaturated"/> before reading each datagram and stop
/// draining the socket while it is set, so datagrams wait in the OS buffer until the application polls.
/// Its messages are already acknowledged, so all of them are queued even past a threshold: one
/// datagram may release every message an ordered channel was holding back. The hard limits are
/// <see cref="MaxEvents"/> plus <see cref="EventSlack"/> events, and <see cref="MaxArenaBytes"/> plus
/// what the channels of one connection can hold. Exceeding the event limit is a logic error and throws.
/// </remarks>
internal sealed class EventQueue
{
    /// <summary>
    /// Events one datagram may add beyond the saturation threshold: the messages held back by 32
    /// ordered channels of 256 each, plus those in the datagram itself.
    /// </summary>
    public const int EventSlack = 32 * 256 + 1024;

    private NetEvent[] _ring;
    private int _head;
    private int _count;
    private byte[] _arena;
    private int _arenaUsed;
    private long _storedBytes; // Across all arrays since the last reclaim.

    /// <summary>Creates a queue. <paramref name="maxEvents"/> and <paramref name="maxArenaBytes"/> are saturation thresholds.</summary>
    public EventQueue(int maxEvents, long maxArenaBytes)
    {
        if (maxEvents < 1 || maxArenaBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEvents), "Event queue limits must be positive.");
        }

        MaxEvents = maxEvents;
        MaxArenaBytes = maxArenaBytes;
        _ring = new NetEvent[Math.Min(256, maxEvents + EventSlack)];
        _arena = new byte[(int)Math.Min(64 * 1024, maxArenaBytes)];
    }

    /// <summary>Saturation threshold for queued events.</summary>
    public int MaxEvents { get; }

    /// <summary>Saturation threshold for payload bytes in the arena.</summary>
    public long MaxArenaBytes { get; }

    /// <summary>Number of queued events.</summary>
    public int Count => _count;

    /// <summary>True when the queue is at or beyond a threshold; hosts stop receiving until the application drains it.</summary>
    public bool IsSaturated => _count >= MaxEvents || _storedBytes >= MaxArenaBytes;

    /// <summary>Starts a new batch; reclaims the arena when every queued event has been polled.</summary>
    public void BeginBatch()
    {
        if (_count == 0)
        {
            _arenaUsed = 0;
            _storedBytes = 0;
        }
    }

    /// <summary>Copies <paramref name="data"/> into the arena and returns a view of the copy.</summary>
    public ReadOnlyMemory<byte> Store(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        if (_arenaUsed + data.Length > _arena.Length)
        {
            long grown = Math.Min((long)_arena.Length * 2, MaxArenaBytes);
            int size = (int)Math.Max(grown, data.Length);
            _arena = new byte[size];
            _arenaUsed = 0;
        }

        data.CopyTo(_arena.AsSpan(_arenaUsed));
        ReadOnlyMemory<byte> view = new(_arena, _arenaUsed, data.Length);
        _arenaUsed += data.Length;
        _storedBytes += data.Length;
        return view;
    }

    /// <summary>Appends an event to the queue.</summary>
    public void Enqueue(in NetEvent e)
    {
        if (_count == _ring.Length)
        {
            Grow();
        }

        _ring[(_head + _count) % _ring.Length] = e;
        _count++;
    }

    /// <summary>Removes the oldest event, if any.</summary>
    public bool TryDequeue(out NetEvent e)
    {
        if (_count == 0)
        {
            e = default;
            return false;
        }

        e = _ring[_head];
        _ring[_head] = default;
        _head = (_head + 1) % _ring.Length;
        _count--;
        return true;
    }

    private void Grow()
    {
        int hardCap = MaxEvents + EventSlack;
        if (_ring.Length >= hardCap)
        {
            throw new InvalidOperationException("Event queue hard limit exceeded; the receive path must honour IsSaturated.");
        }

        NetEvent[] next = new NetEvent[Math.Min(_ring.Length * 2, hardCap)];
        for (int i = 0; i < _count; i++)
        {
            next[i] = _ring[(_head + i) % _ring.Length];
        }

        _ring = next;
        _head = 0;
    }
}
