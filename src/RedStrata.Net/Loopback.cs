using System;

namespace RedStrata.Net;

/// <summary>
/// In-memory connected datagram pair. Each direction is a bounded ring of preallocated slots;
/// a send copies the datagram once into the receiver's slab. Thread-safe (one lock per inbox).
/// Steady-state send and receive allocate nothing.
/// </summary>
public static class Loopback
{
    /// <summary>Host ids used for the two endpoints of a pair (simulated addresses).</summary>
    private const uint HostA = 0x4C4F_0001u;
    private const uint HostB = 0x4C4F_0002u;

    /// <summary>
    /// Creates two connected sockets A and B with addresses <c>Sim(HostA, 1)</c> and <c>Sim(HostB, 1)</c>.
    /// </summary>
    /// <param name="capacity">Datagrams that can be queued per direction before sends fail.</param>
    /// <param name="maxDatagram">Largest accepted datagram; larger sends fail.</param>
    public static (IDatagramSocket A, IDatagramSocket B) CreatePair(int capacity = 1024, int maxDatagram = 1500)
    {
        if (capacity < 1 || capacity > 1 << 20) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (maxDatagram < 1 || maxDatagram > 65535) throw new ArgumentOutOfRangeException(nameof(maxDatagram));
        var a = new LoopbackSocket(NetAddress.Sim(HostA, 1), capacity, maxDatagram);
        var b = new LoopbackSocket(NetAddress.Sim(HostB, 1), capacity, maxDatagram);
        a.Link(b);
        b.Link(a);
        return (a, b);
    }
}

/// <summary>One end of a <see cref="Loopback"/> pair. Owns the inbound ring buffer.</summary>
internal sealed class LoopbackSocket : IDatagramSocket
{
    private readonly object _gate = new();
    private readonly byte[] _slab;
    private readonly int[] _lengths;
    private readonly int _capacity;
    private readonly int _maxDatagram;
    private int _head;
    private int _count;
    private LoopbackSocket? _peer;
    private NetAddress _remote;
    private volatile bool _disposed;

    internal LoopbackSocket(NetAddress local, int capacity, int maxDatagram)
    {
        LocalAddress = local;
        _capacity = capacity;
        _maxDatagram = maxDatagram;
        _slab = new byte[capacity * maxDatagram];
        _lengths = new int[capacity];
    }

    /// <inheritdoc />
    public NetAddress LocalAddress { get; }

    internal void Link(LoopbackSocket peer)
    {
        _peer = peer;
        _remote = peer.LocalAddress;
    }

    /// <inheritdoc />
    public bool Send(ReadOnlySpan<byte> data, in NetAddress to)
    {
        LoopbackSocket? peer = _peer;
        if (_disposed || peer is null || data.Length > _maxDatagram || to != _remote) return false;
        return peer.Enqueue(data);
    }

    private bool Enqueue(ReadOnlySpan<byte> data)
    {
        lock (_gate)
        {
            if (_disposed || _count == _capacity) return false;
            int slot = _head + _count;
            if (slot >= _capacity) slot -= _capacity;
            data.CopyTo(_slab.AsSpan(slot * _maxDatagram, data.Length));
            _lengths[slot] = data.Length;
            _count++;
            return true;
        }
    }

    /// <inheritdoc />
    public int Receive(Span<byte> buffer, out NetAddress from)
    {
        from = _remote;
        if (_disposed) return -1;
        lock (_gate)
        {
            if (_count == 0) return -1;
            int len = _lengths[_head];
            int offset = _head * _maxDatagram;
            _head = _head + 1 == _capacity ? 0 : _head + 1;
            _count--;
            // Datagram larger than the caller's buffer is consumed and dropped, as UDP does.
            if (len > buffer.Length) return -1;
            _slab.AsSpan(offset, len).CopyTo(buffer);
            return len;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            _count = 0;
        }
    }
}
