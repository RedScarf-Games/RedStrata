using System;
using System.Collections.Generic;

namespace RedStrata.Net;

/// <summary>Network impairment settings for <see cref="SimulatedNetwork"/>.</summary>
public sealed class SimulatedNetworkOptions
{
    /// <summary>Base one-way latency in milliseconds.</summary>
    public int LatencyMs = 0;
    /// <summary>Uniform random jitter added to latency, 0..JitterMs.</summary>
    public int JitterMs = 0;
    /// <summary>Probability in [0,1] that a datagram is dropped.</summary>
    public double Loss = 0;
    /// <summary>Probability in [0,1] that a datagram is duplicated.</summary>
    public double Duplicate = 0;
    /// <summary>Probability in [0,1] that a datagram gets an extra delay (reordering).</summary>
    public double Reorder = 0;
    /// <summary>Extra delay applied to reordered datagrams, in milliseconds.</summary>
    public int ReorderDelayMs = 20;
    /// <summary>Bandwidth per sending endpoint in bits per second; 0 means unlimited.</summary>
    public long BandwidthBps = 0;
    /// <summary>Maximum datagrams queued per receiving endpoint.</summary>
    public int MaxQueue = 4096;
    /// <summary>Random seed for deterministic runs.</summary>
    public int Seed = 1;
}

/// <summary>
/// In-memory datagram network for deterministic tests. Time is driven by the caller via
/// <see cref="Advance"/>. Datagrams are scheduled with latency, jitter, loss, duplication,
/// reordering and per-sender bandwidth limits. Steady-state operation does not allocate:
/// datagram buffers are pooled and each endpoint keeps a struct min-heap ordered by
/// (due time, sequence number).
/// </summary>
public sealed class SimulatedNetwork : IClock
{
    private readonly SimulatedNetworkOptions _opt;
    private readonly Random _rng;
    private readonly Dictionary<ulong, Endpoint> _endpoints = new();
    private long _now;
    private uint _nextHost = 1;
    private long _seq;
    private byte[][] _pool = new byte[64][];
    private int _poolCount;

    private struct Pending
    {
        public long Due;
        public long Seq;
        public NetAddress From;
        public byte[] Buffer;
        public int Length;
    }

    /// <summary>Creates a network with the given impairments.</summary>
    public SimulatedNetwork(SimulatedNetworkOptions? options = null)
    {
        _opt = options ?? new SimulatedNetworkOptions();
        _rng = new Random(_opt.Seed);
    }

    /// <summary>Current simulated time in milliseconds.</summary>
    public long NowMs => _now;

    /// <summary>Impairment options (mutable between steps for scenario changes).</summary>
    public SimulatedNetworkOptions Options => _opt;

    /// <summary>Advances simulated time by <paramref name="deltaMs"/>.</summary>
    public void Advance(long deltaMs) => _now += deltaMs;

    /// <summary>Creates a new endpoint on a fresh simulated host.</summary>
    public IDatagramSocket CreateEndpoint(ushort port = 1000)
    {
        uint host = _nextHost++;
        return CreateEndpoint(host, port);
    }

    /// <summary>Creates an endpoint with a specific host id and port.</summary>
    public IDatagramSocket CreateEndpoint(uint host, ushort port)
    {
        var addr = NetAddress.Sim(host, port);
        if (_endpoints.ContainsKey(addr.SimKey))
            throw new InvalidOperationException($"Endpoint {addr} already exists.");
        var ep = new Endpoint(this, addr);
        _endpoints.Add(addr.SimKey, ep);
        return ep;
    }

    private byte[] RentBuffer()
    {
        if (_poolCount > 0) return _pool[--_poolCount];
        return new byte[UdpDatagramSocket.MaxDatagram];
    }

    private void ReturnBuffer(byte[] buffer)
    {
        if (_poolCount == _pool.Length) Array.Resize(ref _pool, _pool.Length * 2);
        _pool[_poolCount++] = buffer;
    }

    private bool Schedule(Endpoint from, ReadOnlySpan<byte> data, in NetAddress to)
    {
        if (to.IsIp) return false;
        if (data.Length > UdpDatagramSocket.MaxDatagram) return false;

        // Sender serialization time (bandwidth).
        long txStart = _now;
        if (_opt.BandwidthBps > 0)
        {
            txStart = Math.Max(_now, from.NextFreeMs);
            long txMs = (data.Length * 8L * 1000L + _opt.BandwidthBps - 1) / _opt.BandwidthBps;
            from.NextFreeMs = txStart + txMs;
            if (txStart - _now > 2000) return false; // bandwidth backlog overflow
        }

        if (_rng.NextDouble() < _opt.Loss) return true; // accepted by sender, lost in flight

        int copies = _rng.NextDouble() < _opt.Duplicate ? 2 : 1;
        for (int c = 0; c < copies; c++)
        {
            long delay = _opt.LatencyMs + (_opt.JitterMs > 0 ? _rng.Next(_opt.JitterMs + 1) : 0);
            if (_opt.Reorder > 0 && _rng.NextDouble() < _opt.Reorder) delay += _opt.ReorderDelayMs;
            long due = txStart + delay;
            if (to.HostIsBroadcast)
            {
                foreach (var kv in _endpoints)
                {
                    if (kv.Value.Address.Port != to.Port || kv.Value == from) continue;
                    Deliver(kv.Value, due, data, from.Address);
                }
            }
            else if (_endpoints.TryGetValue(to.SimKey, out var dst))
            {
                Deliver(dst, due, data, from.Address);
            }
        }
        return true;
    }

    private void Deliver(Endpoint dst, long due, ReadOnlySpan<byte> data, NetAddress from)
    {
        if (dst.Count >= _opt.MaxQueue) return;
        byte[] buffer = RentBuffer();
        data.CopyTo(buffer);
        dst.Push(new Pending { Due = due, Seq = ++_seq, From = from, Buffer = buffer, Length = data.Length });
    }

    private sealed class Endpoint : IDatagramSocket
    {
        private readonly SimulatedNetwork _net;
        private Pending[] _heap = new Pending[16];
        private int _count;
        public readonly NetAddress Address;
        public long NextFreeMs;
        private bool _disposed;

        public Endpoint(SimulatedNetwork net, NetAddress address)
        {
            _net = net;
            Address = address;
        }

        public int Count => _count;

        public NetAddress LocalAddress => Address;

        public bool Send(ReadOnlySpan<byte> data, in NetAddress to)
        {
            if (_disposed) return false;
            return _net.Schedule(this, data, to);
        }

        public int Receive(Span<byte> buffer, out NetAddress from)
        {
            from = default;
            if (_disposed || _count == 0) return -1;
            if (_heap[0].Due > _net._now) return -1;
            Pending p = PopMin();
            int n = Math.Min(buffer.Length, p.Length);
            p.Buffer.AsSpan(0, n).CopyTo(buffer);
            from = p.From;
            _net.ReturnBuffer(p.Buffer);
            return n;
        }

        public void Push(Pending p)
        {
            if (_count == _heap.Length) Array.Resize(ref _heap, _heap.Length * 2);
            int i = _count++;
            _heap[i] = p;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (!Less(_heap[i], _heap[parent])) break;
                (_heap[i], _heap[parent]) = (_heap[parent], _heap[i]);
                i = parent;
            }
        }

        private Pending PopMin()
        {
            Pending top = _heap[0];
            _count--;
            if (_count > 0)
            {
                _heap[0] = _heap[_count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, m = i;
                    if (l < _count && Less(_heap[l], _heap[m])) m = l;
                    if (r < _count && Less(_heap[r], _heap[m])) m = r;
                    if (m == i) break;
                    (_heap[i], _heap[m]) = (_heap[m], _heap[i]);
                    i = m;
                }
            }
            _heap[_count] = default;
            return top;
        }

        private static bool Less(in Pending a, in Pending b) =>
            a.Due < b.Due || (a.Due == b.Due && a.Seq < b.Seq);

        public void Dispose()
        {
            _disposed = true;
            _net._endpoints.Remove(Address.SimKey);
        }
    }
}
