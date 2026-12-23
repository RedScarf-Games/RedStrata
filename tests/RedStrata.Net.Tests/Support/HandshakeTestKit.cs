using System;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;

namespace RedStrata.Net.Tests.Support;

/// <summary>Filter applied to each in-flight datagram. Return null to drop it, or a replacement buffer.</summary>
public delegate byte[]? DatagramFilter(NetAddress from, NetAddress to, byte[] datagram);

/// <summary>One datagram waiting in the in-memory network.</summary>
public readonly record struct InFlight(NetAddress From, NetAddress To, byte[] Data);

/// <summary>Deterministic in-memory datagram pump with optional loss and mutation.</summary>
public sealed class HandshakePump
{
    private readonly Queue<InFlight> _queue = new();
    private ulong _lcg;
    private readonly int _lossPercent;

    /// <summary>Creates a pump. <paramref name="lossPercent"/> drops that share of datagrams using a fixed LCG seed.</summary>
    public HandshakePump(int lossPercent = 0, ulong seed = 0x9E3779B97F4A7C15UL)
    {
        _lossPercent = lossPercent;
        _lcg = seed;
    }

    /// <summary>Optional filter applied before loss decisions.</summary>
    public DatagramFilter? Filter { get; set; }

    /// <summary>Number of datagrams queued.</summary>
    public int Pending => _queue.Count;

    /// <summary>Total datagrams offered to the pump.</summary>
    public int Sent { get; private set; }

    /// <summary>Datagrams dropped by loss or filter.</summary>
    public int Dropped { get; private set; }

    /// <summary>Queues a datagram from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public void Enqueue(NetAddress from, NetAddress to, ReadOnlySpan<byte> datagram)
    {
        Sent++;
        byte[] data = datagram.ToArray();
        if (Filter is not null)
        {
            byte[]? replaced = Filter(from, to, data);
            if (replaced is null)
            {
                Dropped++;
                return;
            }
            data = replaced;
        }
        if (_lossPercent > 0 && NextRandom() % 100 < (ulong)_lossPercent)
        {
            Dropped++;
            return;
        }
        _queue.Enqueue(new InFlight(from, to, data));
    }

    /// <summary>Removes and returns the next datagram, or false when the queue is empty.</summary>
    public bool TryDequeue(out InFlight item)
    {
        if (_queue.Count == 0)
        {
            item = default;
            return false;
        }
        item = _queue.Dequeue();
        return true;
    }

    /// <summary>Discards everything still queued.</summary>
    public void Clear() => _queue.Clear();

    private ulong NextRandom()
    {
        _lcg = _lcg * 6364136223846793005UL + 1442695040888963407UL;
        return _lcg >> 33;
    }
}

/// <summary>Binds a fixed source address to the pump and implements <see cref="IHandshakeOutput"/>.</summary>
public sealed class HandshakeOutbox(HandshakePump pump, NetAddress from) : IHandshakeOutput
{
    /// <summary>Queues the datagram for delivery.</summary>
    public void Send(in NetAddress to, ReadOnlySpan<byte> datagram) => pump.Enqueue(from, to, datagram);
}

/// <summary>Captures datagrams sent to a sink without delivering them.</summary>
public sealed class CaptureOutput : IHandshakeOutput
{
    private readonly List<(NetAddress To, byte[] Data)> _sent = new();

    /// <summary>Everything sent so far, in order.</summary>
    public IReadOnlyList<(NetAddress To, byte[] Data)> Sent => _sent;

    /// <summary>Records the datagram.</summary>
    public void Send(in NetAddress to, ReadOnlySpan<byte> datagram) => _sent.Add((to, datagram.ToArray()));
}

/// <summary>A complete client and server handshake wired through an in-memory pump.</summary>
public sealed class HandshakeRig : IDisposable
{
    /// <summary>Default client address.</summary>
    public static readonly NetAddress ClientAddress = NetAddress.Sim(1, 4000);

    /// <summary>Default server address.</summary>
    public static readonly NetAddress ServerAddress = NetAddress.Sim(2, 7000);

    /// <summary>Protocol identifier used by the rig configs.</summary>
    public const ulong ProtocolId = 0x52535445_53540001UL;

    /// <summary>Connect payload sent by default.</summary>
    public static readonly byte[] DefaultPayload = { 0x68, 0x65, 0x6C, 0x6C, 0x6F };

    private readonly ICryptoProvider _crypto;
    private readonly HandshakeOutbox _serverOut;
    private readonly HandshakeOutbox _clientOut;

    /// <summary>Creates a rig. Server keys are generated fresh per rig.</summary>
    public HandshakeRig(
        NetConfig? serverConfig = null,
        NetConfig? clientConfig = null,
        ITrustStore? trust = null,
        Func<NetAddress, ReadOnlyMemory<byte>, NetReason>? admission = null,
        int lossPercent = 0,
        ulong seed = 0x9E3779B97F4A7C15UL,
        ReadOnlyMemory<byte>? payload = null)
    {
        _crypto = BclCryptoProvider.Instance;
        ServerKey = EcdsaIdentityKey.Generate();
        Pump = new HandshakePump(lossPercent, seed);
        _serverOut = new HandshakeOutbox(Pump, ServerAddress);
        _clientOut = new HandshakeOutbox(Pump, ClientAddress);

        NetConfig sCfg = serverConfig ?? DefaultConfig();
        NetConfig cCfg = clientConfig ?? DefaultConfig();
        Server = new ServerHandshake(sCfg, _crypto, ServerKey, admission ?? ((a, p) => NetReason.None));
        byte[] pin = PinnedTrustStore.Fingerprint(_crypto, ServerKey.PublicKey);
        trust ??= new PinnedTrustStore(_crypto, ServerAddress, pin);
        Client = new ClientHandshake(cCfg, _crypto, ServerAddress, trust, payload ?? DefaultPayload);
    }

    /// <summary>Server identity key.</summary>
    public EcdsaIdentityKey ServerKey { get; }

    /// <summary>Server side handshake under test.</summary>
    public ServerHandshake Server { get; }

    /// <summary>Client side handshake under test.</summary>
    public ClientHandshake Client { get; }

    /// <summary>The in-memory network.</summary>
    public HandshakePump Pump { get; }

    /// <summary>Current simulated time in milliseconds.</summary>
    public long NowMs { get; set; }

    /// <summary>Latest client result.</summary>
    public HandshakeResult ClientResult { get; private set; } = HandshakeResult.Pending;

    /// <summary>Latest server result for the most recent datagram that produced a terminal state.</summary>
    public HandshakeResult ServerResult { get; private set; } = HandshakeResult.Pending;

    /// <summary>Session established on the server side, if any.</summary>
    public HandshakeSession? ServerSession { get; private set; }

    /// <summary>Default NetConfig for both sides.</summary>
    public static NetConfig DefaultConfig(uint protocolVersion = 1, int handshakeTimeoutMs = 5000) => new()
    {
        ProtocolId = ProtocolId,
        ProtocolVersion = protocolVersion,
        HandshakeTimeoutMs = handshakeTimeoutMs,
    };

    /// <summary>Starts the client handshake.</summary>
    public void Start() => Client.Start(NowMs, _clientOut);

    /// <summary>Delivers one queued datagram, routing it to the matching side.</summary>
    public void DeliverOne(InFlight item)
    {
        if (item.To == ServerAddress)
        {
            HandshakeResult r = Server.Process(item.From, item.Data, NowMs, _serverOut);
            if (r.Status == HandshakeStatus.Complete)
            {
                ServerSession ??= r.Session;
                ServerResult = r;
            }
            else if (r.Status == HandshakeStatus.Failed)
            {
                ServerResult = r;
            }
        }
        else if (item.To == ClientAddress)
        {
            HandshakeResult r = Client.Process(item.From, item.Data, NowMs, _clientOut);
            if (r.Status != HandshakeStatus.Pending)
            {
                ClientResult = r;
            }
        }
    }

    /// <summary>Advances time by <paramref name="stepMs"/>, delivering queued datagrams and ticking both sides.</summary>
    public void Step(long stepMs = 10)
    {
        int guard = 0;
        while (Pump.TryDequeue(out InFlight item) && guard++ < 10000)
        {
            DeliverOne(item);
        }
        NowMs += stepMs;
        Server.Update(NowMs);
        if (ClientResult.Status == HandshakeStatus.Pending)
        {
            HandshakeResult r = Client.Update(NowMs, _clientOut);
            if (r.Status != HandshakeStatus.Pending)
            {
                ClientResult = r;
            }
        }
    }

    /// <summary>Steps until both sides are terminal or <paramref name="untilMs"/> is reached.</summary>
    public void RunUntilDone(long untilMs)
    {
        while (NowMs < untilMs && (ClientResult.Status == HandshakeStatus.Pending || ServerSession is null))
        {
            Step();
        }
    }

    /// <summary>Disposes server identity key.</summary>
    public void Dispose()
    {
        ServerKey.Dispose();
    }
}
