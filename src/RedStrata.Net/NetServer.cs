using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Net.Discovery;
using RedStrata.Net.Handshake;
using RedStrata.Net.Transport;

using RedStrata.Core.Serialization;

namespace RedStrata.Net;

/// <summary>
/// Server-side connection host. Drives the handshake, the reliable transport and LAN discovery over one socket.
/// Call <see cref="Update"/> once per tick, then drain <see cref="Poll"/>. Payloads returned by Poll are
/// valid until the next call to <see cref="Update"/>.
/// </summary>
public sealed class NetServer
{
    private const int MaxDatagramsPerUpdate = 1024;

    private readonly NetConfig _config;
    private readonly IDatagramSocket _socket;
    private readonly IServerHandshake _handshake;
    private readonly IClock _clock;
    private readonly NetHostCore _core;
    private readonly byte[] _recv = new byte[2048];
    private readonly Counter? _handshakesOk;
    private readonly Counter? _handshakesFailed;

    /// <summary>Creates a server host. The config is validated; the socket and handshake are owned by the caller.</summary>
    public NetServer(NetConfig config, IDatagramSocket socket, IServerHandshake handshake, IClock clock, MetricsRegistry? metrics = null)
    {
        config.Validate();
        _config = config;
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _handshake = handshake ?? throw new ArgumentNullException(nameof(handshake));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _core = new NetHostCore(socket, config, metrics, "net.server");
        _handshakesOk = metrics?.Counter("net.server.handshakes_ok");
        _handshakesFailed = metrics?.Counter("net.server.handshakes_failed");
    }

    /// <summary>Optional LAN discovery responder that answers discovery datagrams on the game socket.</summary>
    public LanDiscoveryResponder? Discovery { get; set; }

    /// <summary>Number of live connections.</summary>
    public int Connections => _core.Count;

    /// <summary>Current time on the server clock in milliseconds, matching transport timestamps.</summary>
    public long NowMs => _clock.NowMs;

    /// <summary>Times an <see cref="Update"/> stopped receiving because it hit <c>MaxDatagramsPerUpdate</c>.</summary>
    public long ReceiveCapHits { get; private set; }

    /// <summary>Times an <see cref="Update"/> stopped receiving because the event queue was saturated.</summary>
    public long ReceiveSaturationExits { get; private set; }

    /// <summary>Datagrams dropped by the host core (malformed, unroutable, or oversize in the receive path).</summary>
    public long DroppedDatagrams { get; private set; }

    /// <summary>Socket receive calls that failed with a socket error.</summary>
    public long SocketReceiveErrors => _socket is UdpDatagramSocket u ? u.ReceiveErrors : 0;

    /// <summary>Datagrams the socket discarded for exceeding the size limit.</summary>
    public long SocketOversizeDrops => _socket is UdpDatagramSocket u ? u.OversizeDrops : 0;

    /// <summary>Transport datagrams that matched no live connection address.</summary>
    public long RouteMisses => _core.RouteMisses;

    /// <summary>Drains the socket, routes datagrams, advances all connections and the handshake.</summary>
    public void Update()
    {
        long now = _clock.NowMs;
        _core.BeginBatch();
        int received = 0;
        for (; received < MaxDatagramsPerUpdate && !_core.Events.IsSaturated; received++)
        {
            int n = _socket.Receive(_recv, out NetAddress from);
            if (n < 0)
            {
                break;
            }

            if (n == 0)
            {
                _core.CountDrop();
                DroppedDatagrams++;
                continue;
            }

            try
            {
                Route(from, _recv.AsSpan(0, n), now);
            }
            catch (WireFormatException)
            {
                _core.CountDrop();
                DroppedDatagrams++;
            }
            catch (ArgumentException)
            {
                _core.CountDrop();
                DroppedDatagrams++;
            }
            catch (IndexOutOfRangeException)
            {
                _core.CountDrop();
                DroppedDatagrams++;
            }
        }

        if (received == MaxDatagramsPerUpdate)
        {
            ReceiveCapHits++;
        }
        else if (_core.Events.IsSaturated)
        {
            ReceiveSaturationExits++;
        }

        _handshake.Update(now);
        _core.UpdateAll(now);
        Discovery?.Update();
    }

    /// <summary>Dequeues the next event. Message payloads are valid until the next <see cref="Update"/>.</summary>
    public bool Poll(out NetEvent evt) => _core.Events.TryDequeue(out evt);

    /// <summary>Sends a message on one connection. Returns false when the id is unknown or the send was refused.</summary>
    public bool Send(ConnectionId id, byte channel, ReadOnlySpan<byte> payload)
    {
        ConnEntry? entry = _core.Find(id);
        return entry is not null && entry.Transport.Send(channel, payload);
    }

    /// <summary>Sends a message on every live connection. Returns how many accepted it.</summary>
    public int Broadcast(byte channel, ReadOnlySpan<byte> payload) => _core.Broadcast(channel, payload);

    /// <summary>Disconnects a connection, sending the reason to the peer. Unknown ids are ignored.</summary>
    public void Disconnect(ConnectionId id, NetReason reason = NetReason.Graceful)
    {
        ConnEntry? entry = _core.Find(id);
        if (entry is not null)
        {
            _core.Disconnect(entry, reason, _clock.NowMs);
        }
    }

    /// <summary>Transport statistics for a connection, or default when the id is unknown.</summary>
    public ConnectionStats GetStats(ConnectionId id) => _core.Find(id)?.Transport.Stats ?? _core.GetClosedStats(id);

    /// <summary>
    /// Address and <see cref="HandshakeSession.Binding"/> of a live connection. False once it is closed, also while its last events
    /// still wait in <see cref="Poll"/>.
    /// </summary>
    public bool TryGetPeer(ConnectionId id, out NetAddress address, out ReadOnlyMemory<byte> binding)
    {
        ConnEntry? entry = _core.Find(id);
        address = entry?.Address ?? default;
        binding = entry?.Binding ?? default;
        return entry is not null;
    }

    private void Route(in NetAddress from, ReadOnlySpan<byte> dg, long now)
    {
        if (dg.Length == 0)
        {
            _core.CountDrop();
            return;
        }

        byte first = dg[0];
        if (PacketTypes.IsHandshake(first))
        {
            HandleHandshake(from, dg, now);
        }
        else if (PacketTypes.IsTransport(first))
        {
            _core.RouteTransport(from, dg, now);
        }
        else if (PacketTypes.IsDiscovery(first) && Discovery is not null && Discovery.TryHandle(from, dg, _socket))
        {
            return;
        }
        else
        {
            _core.CountDrop();
        }
    }

    private void HandleHandshake(in NetAddress from, ReadOnlySpan<byte> dg, long now)
    {
        HandshakeResult result = _handshake.Process(from, dg, now, _core);
        switch (result.Status)
        {
            case HandshakeStatus.Complete:
                _handshakesOk?.Add();
                Admit(from, result.Session!, now);
                break;
            case HandshakeStatus.Failed:
                _handshakesFailed?.Add();
                break;
        }
    }

    private void Admit(in NetAddress from, HandshakeSession session, long now)
    {
        if (_core.Find(from) is null && _core.Count >= _config.MaxConnections)
        {
            // Tell the peer it was refused for capacity without registering a connection.
            using var refused = new TransportConnection(_config, session, now);
            refused.Disconnect(NetReason.ServerFull, now, new AddressSink(_core, from));
            _handshakesFailed?.Add();
            return;
        }

        _core.Add(from, new TransportConnection(_config, session, now), session.Binding);
    }
}
