using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Net;

namespace RedStrata.Net.Discovery;

/// <summary>
/// LAN discovery client. Broadcasts nonce-tagged queries, collects matching responses and keeps a
/// deterministically sorted, bounded list of servers that expires when they stop answering.
/// </summary>
public sealed class LanDiscovery : IDiscoveryProvider, IDisposable
{
    /// <summary>Default game port of a server; discovery is answered on the game port.</summary>
    public const ushort DefaultGamePort = 27500;

    private const int FindPollMs = 20;
    private const int RoundSlots = 4;
    private const int MaxDrainPerUpdate = 64;

    private readonly IDatagramSocket _socket;
    private readonly IClock _clock;
    private readonly NetAddress _broadcast;
    private readonly ulong _protocolId;
    private readonly uint _protocolVersion;
    private readonly LanDiscoveryOptions _options;
    private readonly List<DiscoveredServer> _servers = new();
    private readonly ulong[] _slotNonce = new ulong[RoundSlots];
    private readonly long[] _slotSentMs = CreateUnusedSlots();
    private readonly byte[] _sendBuffer = new byte[DiscoveryWire.QueryPadTo];
    private readonly byte[] _recvBuffer = new byte[DiscoveryWire.MaxResponseSize + 1];
    private ulong _rng;
    private int _nextSlot;
    private bool _running;
    private long _nextQueryMs;

    /// <summary>Creates a discovery client.</summary>
    /// <param name="socket">Socket used for queries and responses. Owned by this instance.</param>
    /// <param name="clock">Time source.</param>
    /// <param name="broadcast">Broadcast address (for example <see cref="NetAddress.SimBroadcast"/>).</param>
    /// <param name="protocolId">Protocol id to search for.</param>
    /// <param name="protocolVersion">Protocol version of this client.</param>
    /// <param name="options">Optional tuning; defaults are used when null.</param>
    public LanDiscovery(IDatagramSocket socket, IClock clock, NetAddress broadcast, ulong protocolId, uint protocolVersion,
        LanDiscoveryOptions? options = null)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _broadcast = broadcast;
        _protocolId = protocolId;
        _protocolVersion = protocolVersion;
        _options = options ?? new LanDiscoveryOptions();
        _rng = _options.Seed;
    }

    /// <summary>
    /// Searches the local network once, with a socket of its own, and returns what answered, ordered as
    /// <see cref="Servers"/> is.
    /// </summary>
    /// <remarks>
    /// Blocks the calling thread for up to <paramref name="timeout"/>, so call it from a worker and not from a frame.
    /// For a list that stays up to date, create a <see cref="LanDiscovery"/> and call <see cref="Update"/>.
    /// </remarks>
    /// <param name="protocolId">Protocol id to search for.</param>
    /// <param name="protocolVersion">Protocol version of this client.</param>
    /// <param name="timeout">How long to listen: more than zero, at most one minute.</param>
    /// <param name="port">Game port of the servers, not zero.</param>
    /// <param name="first">Return as soon as a server with an identity fingerprint has answered.</param>
    /// <exception cref="ArgumentOutOfRangeException">The timeout or the port is out of range.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The socket could not be set up.</exception>
    public static IReadOnlyList<DiscoveredServer> Find(ulong protocolId, uint protocolVersion, TimeSpan timeout,
        ushort port = DefaultGamePort, bool first = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(timeout, TimeSpan.FromMinutes(1));
        ArgumentOutOfRangeException.ThrowIfZero(port);

        var options = new LanDiscoveryOptions();
        options.ExtraTargets.AddRange(DiscoveryTargets.Build(port));
        var socket = new UdpDatagramSocket(new IPEndPoint(IPAddress.Any, 0));
        var broadcast = NetAddress.FromIp(new IPEndPoint(IPAddress.Broadcast, port));
        var clock = new ElapsedClock();
        using var search = new LanDiscovery(socket, clock, broadcast, protocolId, protocolVersion, options);
        socket.EnableBroadcast(true);
        return Collect(search, clock, timeout, first);
    }

    /// <summary>The blocking part of <see cref="Find"/>, separate so that tests can run it over loopback.</summary>
    internal static DiscoveredServer[] Collect(LanDiscovery search, IClock clock, TimeSpan timeout, bool first)
    {
        long deadline = clock.NowMs + (long)Math.Ceiling(timeout.TotalMilliseconds);
        search.Start();
        while (true)
        {
            long now = clock.NowMs;
            search.Update(now);
            if (now >= deadline || (first && search.HasIdentifiedServer())) break;
            Thread.Sleep((int)Math.Min(FindPollMs, deadline - now));
        }

        return [.. search._servers];
    }

    private bool HasIdentifiedServer()
    {
        foreach (DiscoveredServer server in _servers)
            if (server.Fingerprint is { Length: DiscoveryWire.FingerprintSize }) return true;
        return false;
    }

    /// <inheritdoc/>
    public IReadOnlyList<DiscoveredServer> Servers => _servers;

    /// <inheritdoc/>
    public event Action? ServersChanged;

    /// <inheritdoc/>
    public void Start()
    {
        if (_running) return;
        _running = true;
        Query();
    }

    /// <inheritdoc/>
    public void Stop()
    {
        if (!_running && _servers.Count == 0) return;
        _running = false;
        bool had = _servers.Count > 0;
        _servers.Clear();
        if (had) ServersChanged?.Invoke();
    }

    /// <summary>Broadcasts one query with a fresh nonce and records it for RTT matching.</summary>
    public void Query()
    {
        ulong nonce = Hash64.Next(ref _rng);
        long now = _clock.NowMs;
        int slot = _nextSlot;
        _nextSlot = (_nextSlot + 1) % RoundSlots;
        _slotNonce[slot] = nonce;
        _slotSentMs[slot] = now;
        int len = DiscoveryWire.EncodeQuery(_sendBuffer, _protocolId, _protocolVersion, nonce);
        _socket.Send(_sendBuffer.AsSpan(0, len), _broadcast);
        List<NetAddress> extra = _options.ExtraTargets;
        for (int i = 0; i < extra.Count; i++)
            _socket.Send(_sendBuffer.AsSpan(0, len), extra[i]);
        _nextQueryMs = now + _options.QueryIntervalMs;
    }

    /// <inheritdoc/>
    public void Update(long nowMs)
    {
        if (!_running) return;
        bool changed = false;
        if (nowMs >= _nextQueryMs) Query();

        for (int i = 0; i < MaxDrainPerUpdate; i++)
        {
            int n = _socket.Receive(_recvBuffer, out NetAddress from);
            if (n < 0) break;
            if (!DiscoveryWire.TryDecodeResponse(_recvBuffer.AsSpan(0, n), out DiscoveryResponse? resp) || resp is null) continue;
            if (resp.ProtocolId != _protocolId) continue;
            int slot = FindSlot(resp.Nonce);
            if (slot < 0) continue;
            changed |= Apply(resp, from, nowMs, nowMs - _slotSentMs[slot]);
        }

        for (int i = _servers.Count - 1; i >= 0; i--)
        {
            if (nowMs - _servers[i].LastSeenMs > _options.ExpiryMs)
            {
                _servers.RemoveAt(i);
                changed = true;
            }
        }

        if (changed)
        {
            SortServers();
            ServersChanged?.Invoke();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _socket.Dispose();
    }

    private sealed class ElapsedClock : IClock
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();

        public long NowMs => _watch.ElapsedMilliseconds;
    }

    private int FindSlot(ulong nonce)
    {
        for (int i = 0; i < RoundSlots; i++)
            if (_slotSentMs[i] != long.MinValue && _slotNonce[i] == nonce) return i;
        return -1;
    }

    private static long[] CreateUnusedSlots()
    {
        var sent = new long[RoundSlots];
        for (int i = 0; i < sent.Length; i++) sent[i] = long.MinValue;
        return sent;
    }

    private bool Apply(DiscoveryResponse resp, in NetAddress from, long nowMs, long rttMs)
    {
        NetAddress addr = from.IsIp
            ? NetAddress.FromIp(new IPEndPoint(from.EndPoint!.Address, resp.GamePort))
            : NetAddress.Sim(from.SimHost, resp.GamePort);

        // The same server can answer on several source addresses (loopback and LAN). Match on the
        // address, or on the same identity fingerprint and game port, so it is listed once.
        DiscoveredServer? existing = null;
        foreach (DiscoveredServer s in _servers)
        {
            if (s.Address.Equals(addr) || SameIdentity(s, resp)) { existing = s; break; }
        }

        if (existing is null)
        {
            if (_servers.Count >= _options.MaxServers) return false;
            existing = new DiscoveredServer(addr);
            _servers.Add(existing);
            ApplyFields(existing, resp, nowMs, rttMs);
            return true;
        }

        bool changed = existing.Name != resp.ServerName
            || existing.PlayerCount != resp.PlayerCount
            || existing.MaxPlayers != resp.MaxPlayers
            || existing.ProtocolVersion != resp.ProtocolVersion
            || !existing.AppInfo.AsSpan().SequenceEqual(resp.AppInfo)
            || !SameFingerprint(existing.Fingerprint, resp.Fingerprint);
        ApplyFields(existing, resp, nowMs, rttMs);
        return changed;
    }

    private static void ApplyFields(DiscoveredServer s, DiscoveryResponse resp, long nowMs, long rttMs)
    {
        s.Name = resp.ServerName;
        s.PlayerCount = resp.PlayerCount;
        s.MaxPlayers = resp.MaxPlayers;
        s.ProtocolVersion = resp.ProtocolVersion;
        s.AppInfo = resp.AppInfo;
        s.Fingerprint = resp.Fingerprint;
        s.LastSeenMs = nowMs;
        s.RttMs = rttMs;
    }

    private static bool SameIdentity(DiscoveredServer s, DiscoveryResponse resp)
    {
        return s.Fingerprint is { Length: DiscoveryWire.FingerprintSize }
            && resp.Fingerprint is { Length: DiscoveryWire.FingerprintSize }
            && s.Address.EndPoint?.Port == resp.GamePort
            && s.Fingerprint.AsSpan().SequenceEqual(resp.Fingerprint);
    }

    private static bool SameFingerprint(byte[]? a, byte[]? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.AsSpan().SequenceEqual(b);
    }

    private void SortServers()
    {
        // Insertion sort: stable, allocation-free, and the list is bounded by MaxServers.
        for (int i = 1; i < _servers.Count; i++)
        {
            DiscoveredServer cur = _servers[i];
            int j = i - 1;
            while (j >= 0 && Compare(_servers[j], cur) > 0)
            {
                _servers[j + 1] = _servers[j];
                j--;
            }
            _servers[j + 1] = cur;
        }
    }

    private static int Compare(DiscoveredServer a, DiscoveredServer b)
    {
        int c = string.CompareOrdinal(a.Name, b.Name);
        if (c != 0) return c;
        return string.CompareOrdinal(a.Address.ToString(), b.Address.ToString());
    }
}
