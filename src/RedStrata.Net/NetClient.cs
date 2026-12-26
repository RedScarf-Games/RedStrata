using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Net.Handshake;
using RedStrata.Net.Transport;

using RedStrata.Core.Serialization;

namespace RedStrata.Net;

/// <summary>Lifecycle state of a <see cref="NetClient"/>.</summary>
public enum NetClientState : byte
{
    /// <summary>Not connected and not trying to connect.</summary>
    Disconnected = 0,

    /// <summary>Handshake in progress.</summary>
    Connecting = 1,

    /// <summary>Handshake complete; messages can be sent.</summary>
    Connected = 2,
}

/// <summary>
/// Client-side connection host for one server. Call <see cref="Connect"/> once, then <see cref="Update"/> per tick
/// and drain <see cref="Poll"/>. Payloads returned by Poll are valid until the next <see cref="Update"/>.
/// </summary>
public sealed class NetClient
{
    private const int MaxDatagramsPerUpdate = 1024;

    private readonly NetConfig _config;
    private readonly IDatagramSocket _socket;
    private readonly IClientHandshake _handshake;
    private readonly NetAddress _server;
    private readonly IClock _clock;
    private readonly NetHostCore _core;
    private readonly byte[] _recv = new byte[2048];
    private bool _started;

    /// <summary>Creates a client host for one server address. The config is validated.</summary>
    public NetClient(NetConfig config, IDatagramSocket socket, IClientHandshake handshake, NetAddress server, IClock clock, MetricsRegistry? metrics = null)
    {
        config.Validate();
        _config = config;
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _handshake = handshake ?? throw new ArgumentNullException(nameof(handshake));
        _server = server;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _core = new NetHostCore(socket, config, metrics, "net.client");
    }

    /// <summary>Current connection state.</summary>
    public NetClientState State { get; private set; } = NetClientState.Disconnected;

    /// <summary>Reason for the last transition to Disconnected (None while connected or never connected).</summary>
    public NetReason Reason { get; private set; }

    /// <summary>Transport statistics for the server connection.</summary>
    public ConnectionStats Stats => _core.Find(_server)?.Transport.Stats ?? default;

    /// <summary>The <see cref="HandshakeSession.Binding"/> of the connection, empty while there is none.</summary>
    public ReadOnlyMemory<byte> Binding => _core.Find(_server)?.Binding ?? default;

    /// <summary>Starts the handshake. Returns false if already started.</summary>
    public bool Connect()
    {
        if (_started)
        {
            return false;
        }

        _started = true;
        State = NetClientState.Connecting;
        Reason = NetReason.None;
        _handshake.Start(_clock.NowMs, _core);
        return true;
    }

    /// <summary>Drains the socket, routes datagrams, advances the handshake and the connection.</summary>
    public void Update()
    {
        long now = _clock.NowMs;
        _core.BeginBatch();
        for (int i = 0; i < MaxDatagramsPerUpdate && !_core.Events.IsSaturated; i++)
        {
            int n = _socket.Receive(_recv, out NetAddress from);
            if (n < 0)
            {
                break;
            }

            if (n == 0 || !(from == _server))
            {
                _core.CountDrop();
                continue;
            }

            try
            {
                Route(_recv.AsSpan(0, n), now);
            }
            catch (WireFormatException)
            {
                _core.CountDrop();
            }
            catch (ArgumentException)
            {
                _core.CountDrop();
            }
            catch (IndexOutOfRangeException)
            {
                _core.CountDrop();
            }
        }

        if (State == NetClientState.Connecting)
        {
            Apply(_handshake.Update(now, _core), now);
        }

        _core.UpdateAll(now);
        if (State == NetClientState.Connected && _core.Count == 0)
        {
            State = NetClientState.Disconnected;
            Reason = _core.LastRemovedReason;
        }
    }

    /// <summary>Dequeues the next event. Message payloads are valid until the next <see cref="Update"/>.</summary>
    public bool Poll(out NetEvent evt) => _core.Events.TryDequeue(out evt);

    /// <summary>Sends a message to the server. Returns false unless connected or if the send was refused.</summary>
    public bool Send(byte channel, ReadOnlySpan<byte> payload)
    {
        if (State != NetClientState.Connected)
        {
            return false;
        }

        ConnEntry? entry = _core.Find(_server);
        return entry is not null && entry.Transport.Send(channel, payload);
    }

    /// <summary>Disconnects from the server, sending the reason when connected. Safe to call in any state.</summary>
    public void Disconnect(NetReason reason = NetReason.Graceful)
    {
        if (State == NetClientState.Connected)
        {
            ConnEntry? entry = _core.Find(_server);
            if (entry is not null)
            {
                _core.Disconnect(entry, reason, _clock.NowMs);
            }
        }
        else if (State == NetClientState.Connecting)
        {
            // No transport yet, so nothing is sent to the server.
        }
        else
        {
            return;
        }

        State = NetClientState.Disconnected;
        Reason = reason;
    }

    private void Route(ReadOnlySpan<byte> dg, long now)
    {
        if (dg.Length == 0)
        {
            _core.CountDrop();
            return;
        }

        byte first = dg[0];
        if (PacketTypes.IsHandshake(first) && State == NetClientState.Connecting)
        {
            Apply(_handshake.Process(_server, dg, now, _core), now);
        }
        else if (PacketTypes.IsTransport(first))
        {
            _core.RouteTransport(_server, dg, now);
        }
        else
        {
            _core.CountDrop();
        }
    }

    private void Apply(HandshakeResult result, long now)
    {
        if (State != NetClientState.Connecting)
        {
            return;
        }

        if (result.Status == HandshakeStatus.Complete && result.Session is not null)
        {
            _core.Add(_server, new TransportConnection(_config, result.Session, now), result.Session.Binding);
            State = NetClientState.Connected;
        }
        else if (result.Status == HandshakeStatus.Failed)
        {
            Fail(result.Reason);
        }
    }

    private void Fail(NetReason reason)
    {
        State = NetClientState.Disconnected;
        Reason = reason;
        _core.Events.Enqueue(new NetEvent(NetEventType.Disconnected, ConnectionId.None, 0, reason, ReadOnlyMemory<byte>.Empty));
    }
}
