using System;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;

namespace RedStrata.Replication.Tests;

/// <summary>Manually advanced clock for deterministic session tests.</summary>
internal sealed class SessManualClock : IClock
{
    public long Now;
    public long NowMs => Now;
}

/// <summary>Owned copy of a net event with its payload detached from the transport buffer.</summary>
internal readonly record struct SessEv(NetEventType Type, ConnectionId Conn, byte Channel, NetReason Reason, byte[] Data);

/// <summary>
/// Server plus clients over a simulated network with a real handshake.
/// Mirrors the Net.Tests ServerClientRig; re-declared because that project is not referenceable.
/// </summary>
internal sealed class SessRig : IDisposable
{
    public static readonly NetAddress ClientAddress = NetAddress.Sim(1, 4000);
    public static readonly NetAddress ServerAddress = NetAddress.Sim(2, 7000);
    public const ulong ProtocolId = 0x52535445_53540001UL;
    public static readonly byte[] DefaultPayload = { 0x68, 0x65, 0x6C, 0x6C, 0x6F };

    private readonly ICryptoProvider _crypto = BclCryptoProvider.Instance;
    private readonly ISigningKey _key = EcdsaIdentityKey.Generate();
    private readonly byte[] _pin;
    private readonly NetConfig _cfg;
    private readonly SessManualClock _clock;
    private readonly Action _tick;
    private readonly Func<IDatagramSocket> _clientFactory;
    private readonly NetAddress _serverAddress;
    private readonly SimulatedNetwork? _sim;

    public NetServer Server { get; }
    public List<NetClient> Clients { get; } = new List<NetClient>();

    public SessRig(SessManualClock clock, Action tick, IDatagramSocket serverSocket, NetAddress serverAddress,
        Func<IDatagramSocket> clientFactory, SimulatedNetwork? sim = null, int maxConnections = 64)
    {
        _sim = sim;
        _clock = clock;
        _tick = tick;
        _clientFactory = clientFactory;
        _serverAddress = serverAddress;
        _pin = PinnedTrustStore.Fingerprint(_crypto, _key.PublicKey);
        _cfg = new NetConfig { ProtocolId = ProtocolId, MaxConnections = maxConnections };
        Server = new NetServer(_cfg, serverSocket, new ServerHandshake(_cfg, _crypto, _key, (a, p) => NetReason.None), clock);
    }

    /// <summary>Creates and connects a client without adding it to <see cref="Clients"/>; the caller owns its Update.</summary>
    public NetClient CreateClient(IDatagramSocket socket)
    {
        var trust = new PinnedTrustStore(_crypto, _serverAddress, _pin);
        var client = new NetClient(_cfg, socket,
            new ClientHandshake(_cfg, _crypto, _serverAddress, trust, DefaultPayload), _serverAddress, _clock);
        client.Connect();
        return client;
    }

    public NetClient AddClient()
    {
        var client = CreateClient(_clientFactory());
        Clients.Add(client);
        return client;
    }

    public void Step(int ticks = 1)
    {
        for (int i = 0; i < ticks; i++)
        {
            _clock.Now += 10;
            _sim?.Advance(10);
            _tick();
            Server.Update();
            foreach (var c in Clients) c.Update();
        }
    }

    public bool RunUntil(Func<bool> condition, int maxTicks = 5000)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            if (condition()) return true;
            Step();
        }
        return condition();
    }

    public List<SessEv> DrainServer() => Drain(Server, null);

    public static List<SessEv> DrainClient(NetClient client) => Drain(null, client);

    private static List<SessEv> Drain(NetServer? server, NetClient? client)
    {
        var list = new List<SessEv>();
        while (true)
        {
            NetEvent ev;
            bool got = server != null ? server.Poll(out ev) : client!.Poll(out ev);
            if (!got) break;
            list.Add(new SessEv(ev.Type, ev.Connection, ev.Channel, ev.Reason, ev.Payload.ToArray()));
        }
        return list;
    }

    public static ConnectionId FirstConnected(List<SessEv> events)
    {
        foreach (var e in events)
            if (e.Type == NetEventType.Connected) return e.Conn;
        return ConnectionId.None;
    }

    public void Dispose() => _key.Dispose();
}
