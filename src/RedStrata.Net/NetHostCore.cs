using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Net.Handshake;
using RedStrata.Net.Transport;

namespace RedStrata.Net;

/// <summary>
/// Connection table, event queue and send path shared by <see cref="NetServer"/> and <see cref="NetClient"/>.
/// Connections are keyed by <see cref="NetAddress.HashKey"/> and by <see cref="ConnectionId"/>.
/// </summary>
internal sealed class NetHostCore : IHandshakeOutput, IMessageSink
{
    private readonly IDatagramSocket _socket;
    private readonly Dictionary<ulong, ConnEntry> _byAddress = new();
    private readonly Dictionary<uint, ConnEntry> _byId = new();
    private readonly List<ConnEntry> _order = new();
    private readonly Counter? _bytesIn;
    private readonly Counter? _bytesOut;
    private readonly Counter? _dropped;
    private readonly Gauge? _connections;
    private uint _nextId = 1;
    private ConnEntry? _current;
    private readonly ConnectionId[] _closedIds = new ConnectionId[ClosedHistory];
    private readonly ConnectionStats[] _closedStats = new ConnectionStats[ClosedHistory];
    private int _closedNext;

    /// <summary>How many recently closed connections keep their final stats for diagnostics.</summary>
    private const int ClosedHistory = 8;

    /// <summary>Creates the core for a socket; metric names are <paramref name="prefix"/> plus a suffix.</summary>
    public NetHostCore(IDatagramSocket socket, NetConfig config, MetricsRegistry? metrics, string prefix)
    {
        _socket = socket;
        int channels = config.Channels.Length;
        // Limits scale with the connection table and channel count; the arena is capped at 64 MiB.
        Events = new EventQueue(
            maxEvents: Math.Min(1 << 20, 64 * config.MaxConnections * channels),
            maxArenaBytes: Math.Min(64L << 20, 4L * config.MaxMessageSize * channels));
        _bytesIn = metrics?.Counter(prefix + ".bytes_in");
        _bytesOut = metrics?.Counter(prefix + ".bytes_out");
        _dropped = metrics?.Counter(prefix + ".packets_dropped");
        _connections = metrics?.Gauge(prefix + ".connections");
    }

    /// <summary>Pending events for the owning host.</summary>
    public EventQueue Events { get; }

    /// <summary>Reason recorded by the most recent connection removal.</summary>
    public NetReason LastRemovedReason { get; private set; }

    /// <summary>Number of live connections.</summary>
    public int Count => _order.Count;

    /// <summary>Counts a datagram that was dropped without being routed.</summary>
    public void CountDrop() => _dropped?.Add();

    /// <summary>Transport datagrams whose source address matched no live connection.</summary>
    public long RouteMisses { get; private set; }

    /// <summary>Final stats of a recently closed connection, or default when it is not in the closed history.</summary>
    public ConnectionStats GetClosedStats(ConnectionId id)
    {
        for (int i = 0; i < ClosedHistory; i++)
        {
            if (_closedIds[i].Value == id.Value && _closedIds[i].Value != 0)
            {
                return _closedStats[i];
            }
        }
        return default;
    }

    /// <summary>Starts a new update batch (reclaims the event arena when drained).</summary>
    public void BeginBatch() => Events.BeginBatch();

    /// <summary>Finds a connection by id, or null.</summary>
    public ConnEntry? Find(ConnectionId id) => _byId.TryGetValue(id.Value, out ConnEntry? c) ? c : null;

    /// <summary>Finds a connection by peer address, or null.</summary>
    public ConnEntry? Find(in NetAddress address) =>
        _byAddress.TryGetValue(address.HashKey, out ConnEntry? c) && c.Address == address ? c : null;

    /// <summary>Registers a connection for <paramref name="address"/>, replacing any stale one, and emits Connected.</summary>
    public ConnectionId Add(NetAddress address, TransportConnection transport, ReadOnlyMemory<byte> binding = default)
    {
        ConnEntry? old = Find(address);
        if (old is not null)
        {
            Remove(old, NetReason.Graceful);
        }

        uint value = _nextId;
        _nextId = _nextId == uint.MaxValue ? 1u : _nextId + 1;
        var id = new ConnectionId(value);
        var entry = new ConnEntry(this, id, address, transport, binding);
        _byAddress[address.HashKey] = entry;
        _byId[value] = entry;
        _order.Add(entry);
        Events.Enqueue(new NetEvent(NetEventType.Connected, id, 0, NetReason.None, ReadOnlyMemory<byte>.Empty));
        _connections?.Set(_order.Count);
        return id;
    }

    /// <summary>Routes a transport datagram to its connection. Returns false when dropped.</summary>
    public bool RouteTransport(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs)
    {
        _bytesIn?.Add(datagram.Length);
        ConnEntry? entry = Find(from);
        if (entry is null)
        {
            RouteMisses++;
            CountDrop();
            return false;
        }

        _current = entry;
        bool ok = entry.Transport.OnDatagram(datagram, nowMs, this, entry);
        _current = null;
        if (!ok)
        {
            CountDrop();
        }

        return ok;
    }

    /// <summary>Sends a message on every live connection; returns how many accepted it.</summary>
    public int Broadcast(byte channel, ReadOnlySpan<byte> payload)
    {
        int sent = 0;
        for (int i = 0; i < _order.Count; i++)
        {
            if (_order[i].Transport.Send(channel, payload))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>Sends sealed disconnect packets for <paramref name="entry"/>, then removes it.</summary>
    public void Disconnect(ConnEntry entry, NetReason reason, long nowMs)
    {
        entry.Transport.Disconnect(reason, nowMs, entry);
        Remove(entry, entry.Transport.Reason);
    }

    /// <summary>Advances every connection, emitting Disconnected for any that closed.</summary>
    public void UpdateAll(long nowMs)
    {
        for (int i = _order.Count - 1; i >= 0; i--)
        {
            ConnEntry entry = _order[i];
            entry.Transport.Update(nowMs, entry);
            if (entry.Transport.State == ConnectionState.Disconnected)
            {
                Remove(entry, entry.Transport.Reason);
            }
        }
    }

    /// <summary>Sends a raw datagram to a peer through the socket.</summary>
    public bool SendRaw(in NetAddress to, ReadOnlySpan<byte> datagram)
    {
        bool ok = _socket.Send(datagram, to);
        if (ok)
        {
            _bytesOut?.Add(datagram.Length);
        }

        return ok;
    }

    /// <summary>Handshake output: sends a datagram to a peer.</summary>
    public void Send(in NetAddress to, ReadOnlySpan<byte> datagram) => SendRaw(to, datagram);

    /// <summary>Transport sink: copies a received payload into the event arena and queues a Message event.</summary>
    public void OnMessage(byte channel, ReadOnlySpan<byte> payload)
    {
        ConnEntry? entry = _current;
        if (entry is null)
        {
            return;
        }

        Events.Enqueue(new NetEvent(NetEventType.Message, entry.Id, channel, NetReason.None, Events.Store(payload)));
    }

    private void Remove(ConnEntry entry, NetReason reason)
    {
        int idx = _order.IndexOf(entry);
        if (idx < 0)
        {
            return;
        }

        int last = _order.Count - 1;
        _order[idx] = _order[last];
        _order.RemoveAt(last);
        _byId.Remove(entry.Id.Value);
        _closedIds[_closedNext] = entry.Id;
        _closedStats[_closedNext] = entry.Transport.Stats;
        _closedNext = (_closedNext + 1) % ClosedHistory;
        if (_byAddress.TryGetValue(entry.Address.HashKey, out ConnEntry? cur) && cur == entry)
        {
            _byAddress.Remove(entry.Address.HashKey);
        }

        entry.Transport.Dispose();
        LastRemovedReason = reason;
        Events.Enqueue(new NetEvent(NetEventType.Disconnected, entry.Id, 0, reason, ReadOnlyMemory<byte>.Empty));
        _connections?.Set(_order.Count);
    }
}

/// <summary>One live connection plus its send path to the peer.</summary>
internal sealed class ConnEntry : IDatagramSink
{
    private readonly NetHostCore _core;

    /// <summary>Creates an entry; the core owns it.</summary>
    public ConnEntry(NetHostCore core, ConnectionId id, NetAddress address, TransportConnection transport, ReadOnlyMemory<byte> binding)
    {
        _core = core;
        Id = id;
        Address = address;
        Transport = transport;
        Binding = binding;
    }

    /// <summary>Connection id reported in events.</summary>
    public ConnectionId Id { get; }

    /// <summary>Peer address.</summary>
    public NetAddress Address { get; }

    /// <summary>Reliable transport state for this peer.</summary>
    public TransportConnection Transport { get; }

    /// <summary>See <see cref="HandshakeSession.Binding"/>.</summary>
    public ReadOnlyMemory<byte> Binding { get; }

    /// <summary>Sends a transport datagram to the peer.</summary>
    public void Send(ReadOnlySpan<byte> datagram) => _core.SendRaw(Address, datagram);
}

/// <summary>Sink that sends to a fixed address without a registered connection.</summary>
internal sealed class AddressSink(NetHostCore core, NetAddress to) : IDatagramSink
{
    /// <summary>Sends a datagram to the bound address.</summary>
    public void Send(ReadOnlySpan<byte> datagram) => core.SendRaw(to, datagram);
}
