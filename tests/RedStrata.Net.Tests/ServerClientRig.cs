using System;
using System.Collections.Generic;


using RedStrata.Net;

using RedStrata.Net.Handshake;
using RedStrata.Net.Security;
using RedStrata.Net.Tests.Support;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>Manually advanced clock for loopback tests.</summary>
internal sealed class ManualClock : IClock
{
    /// <summary>Current time in milliseconds.</summary>
    public long Now;

    /// <inheritdoc />
    public long NowMs => Now;
}

/// <summary>Real wall clock for UDP tests.</summary>
internal sealed class WallClock : IClock
{
    /// <inheritdoc />
    public long NowMs => Environment.TickCount64;
}

/// <summary>A received event copied out of the server or client queue.</summary>
internal readonly record struct Ev(NetEventType Type, ConnectionId Conn, byte Channel, NetReason Reason, byte[] Data);

/// <summary>Wires one NetServer and several NetClients over a caller-supplied clock and sockets.</summary>
internal sealed class ScRig : IDisposable
{
    private readonly ICryptoProvider _crypto = BclCryptoProvider.Instance;
    private readonly EcdsaIdentityKey _key = EcdsaIdentityKey.Generate();
    private readonly byte[] _pin;
    private readonly NetConfig _cfg;
    private readonly Func<IDatagramSocket> _clientFactory;
    private readonly Action _tick;
    private readonly IClock _clock;

    /// <summary>The server under test.</summary>
    public readonly NetServer Server;

    /// <summary>Server address clients connect to.</summary>
    public readonly NetAddress ServerAddress;

    /// <summary>Clients created by <see cref="AddClient"/>.</summary>
    public readonly List<NetClient> Clients = new();

    /// <summary>Creates a rig. <paramref name="tick"/> advances time by one millisecond.</summary>
    public ScRig(IClock clock, Action tick, IDatagramSocket serverSocket, NetAddress serverAddress,
        Func<IDatagramSocket> clientFactory, int maxConnections = 64,
        Func<NetAddress, ReadOnlyMemory<byte>, NetReason>? admission = null)
    {
        _clock = clock;
        _tick = tick;
        ServerAddress = serverAddress;
        _clientFactory = clientFactory;
        _cfg = new NetConfig { ProtocolId = HandshakeRig.ProtocolId, MaxConnections = maxConnections };
        _pin = PinnedTrustStore.Fingerprint(_crypto, _key.PublicKey);
        var hs = new ServerHandshake(_cfg, _crypto, _key, admission ?? ((a, p) => NetReason.None));
        Server = new NetServer(_cfg, serverSocket, hs, clock);
    }

    /// <summary>Creates a client with the correct pinned key unless <paramref name="pin"/> is given.</summary>
    public NetClient AddClient(byte[]? pin = null, ReadOnlyMemory<byte>? payload = null, NetConfig? config = null)
    {
        IDatagramSocket sock = _clientFactory();
        var trust = new PinnedTrustStore(_crypto, ServerAddress, pin ?? _pin);
        NetConfig cfg = config ?? _cfg;
        var hs = new ClientHandshake(cfg, _crypto, ServerAddress, trust, payload ?? HandshakeRig.DefaultPayload);
        var client = new NetClient(cfg, sock, hs, ServerAddress, _clock);
        Clients.Add(client);
        return client;
    }

    /// <summary>Advances time by one tick and updates the server and every client.</summary>
    public void Step(int ticks = 1)
    {
        for (int i = 0; i < ticks; i++)
        {
            _tick();
            Server.Update();
            for (int c = 0; c < Clients.Count; c++) Clients[c].Update();
        }
    }

    /// <summary>Advances time, updating clients only (the server is paused).</summary>
    public void StepClientsOnly(int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            _tick();
            for (int c = 0; c < Clients.Count; c++) Clients[c].Update();
        }
    }

    /// <summary>Steps until <paramref name="cond"/> holds or the budget is spent.</summary>
    public bool RunUntil(Func<bool> cond, int maxTicks = 5000)
    {
        for (int t = 0; t < maxTicks; t++)
        {
            if (cond()) return true;
            Step(1);
        }
        return cond();
    }

    /// <summary>Drains all pending server events into a list with copied payloads.</summary>
    public List<Ev> DrainServer() => Drain(Server, null);

    /// <summary>Drains all pending events of one client into a list with copied payloads.</summary>
    public static List<Ev> DrainClient(NetClient client) => Drain(null, client);

    private static List<Ev> Drain(NetServer? server, NetClient? client)
    {
        var list = new List<Ev>();
        while (true)
        {
            bool ok = server is not null ? server.Poll(out NetEvent e) : client!.Poll(out e);
            if (!ok) break;
            list.Add(new Ev(e.Type, e.Connection, e.Channel, e.Reason, e.Payload.ToArray()));
        }
        return list;
    }

    /// <summary>Returns the first connection id the server reports as Connected.</summary>
    public static ConnectionId FirstConnected(List<Ev> events)
    {
        foreach (Ev e in events)
            if (e.Type == NetEventType.Connected) return e.Conn;
        return ConnectionId.None;
    }

    /// <inheritdoc />
    public void Dispose() => _key.Dispose();
}

