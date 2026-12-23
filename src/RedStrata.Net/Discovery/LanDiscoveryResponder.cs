using System;
using System.Collections.Generic;
using RedStrata.Net;

namespace RedStrata.Net.Discovery;

/// <summary>
/// Answers LAN discovery queries for one server. Either owns a socket pumped by <see cref="Update"/>,
/// or is driven by <see cref="TryHandle"/> from a host that already reads the socket (for example NetServer).
/// </summary>
public sealed class LanDiscoveryResponder : IDisposable
{
    private const int MaxDrainPerUpdate = 64;
    private const int RateBurst = 4;
    private const long RateRefillMs = 500;
    private const int RateEntries = 256;
    private const int GlobalBurst = 64;
    private const long GlobalRefillMs = 10;

    private readonly IDatagramSocket? _socket;
    private readonly IClock _clock;
    private readonly ulong _protocolId;
    private readonly uint _protocolVersion;
    private readonly ushort _gamePort;
    private readonly DiscoveryRateLimiter _limiter = new(RateBurst, RateRefillMs, RateEntries);
    private readonly byte[] _recvBuffer = new byte[DiscoveryWire.QueryPadTo + 1];
    private byte[] _appInfo = Array.Empty<byte>();
    private byte[]? _fingerprint;
    private string _name = string.Empty;
    private int _globalTokens = GlobalBurst;
    private long _globalLastMs;

    /// <summary>Creates a responder.</summary>
    /// <param name="socket">Optional owned socket. Null for TryHandle-only mode.</param>
    /// <param name="clock">Clock used for rate limiting.</param>
    /// <param name="protocolId">Only queries with this protocol id are answered.</param>
    /// <param name="protocolVersion">Protocol version advertised in responses.</param>
    /// <param name="gamePort">Game port advertised in responses.</param>
    public LanDiscoveryResponder(IDatagramSocket? socket, IClock clock, ulong protocolId, uint protocolVersion, ushort gamePort)
    {
        _socket = socket;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _protocolId = protocolId;
        _protocolVersion = protocolVersion;
        _gamePort = gamePort;
    }

    /// <summary>Display name. Truncated to <see cref="DiscoveryWire.MaxNameBytes"/> UTF-8 bytes on send.</summary>
    public string ServerName
    {
        get => _name;
        set => _name = value ?? string.Empty;
    }

    /// <summary>Current player count.</summary>
    public ushort PlayerCount { get; set; }

    /// <summary>Maximum player count.</summary>
    public ushort MaxPlayers { get; set; }

    /// <summary>Opaque application blob. Copied; longer input is truncated to 256 bytes.</summary>
    public void SetAppInfo(ReadOnlySpan<byte> info)
    {
        int n = Math.Min(info.Length, DiscoveryWire.MaxAppBytes);
        _appInfo = info[..n].ToArray();
    }

    /// <summary>Identity fingerprint. Must be exactly 32 bytes to be sent; null clears it.</summary>
    public void SetFingerprint(ReadOnlySpan<byte> fingerprint)
    {
        _fingerprint = fingerprint.Length == DiscoveryWire.FingerprintSize ? fingerprint.ToArray() : null;
    }

    /// <summary>Drains up to 64 datagrams from the owned socket and handles them. No-op without a socket.</summary>
    public void Update()
    {
        if (_socket is null) return;
        for (int i = 0; i < MaxDrainPerUpdate; i++)
        {
            int n = _socket.Receive(_recvBuffer, out NetAddress from);
            if (n < 0) break;
            TryHandle(from, _recvBuffer.AsSpan(0, n), _socket);
        }
    }

    /// <summary>
    /// Handles one datagram. Returns true when the datagram is a discovery packet (consumed, even if ignored),
    /// false when it is not in the discovery range and the caller should process it.
    /// </summary>
    public bool TryHandle(in NetAddress from, ReadOnlySpan<byte> datagram, IDatagramSocket replySocket)
    {
        if (datagram.Length == 0 || !PacketTypes.IsDiscovery(datagram[0])) return false;
        if (datagram[0] != DiscoveryWire.QueryType) return true;
        if (!DiscoveryWire.TryDecodeQuery(datagram, out DiscoveryQuery query)) return true;
        if (query.ProtocolId != _protocolId) return true;
        if (!_limiter.TryTake(from.HashKey, _clock.NowMs)) return true;

        Span<byte> reply = stackalloc byte[DiscoveryWire.MaxResponseSize];
        int len = DiscoveryWire.EncodeResponse(reply, query.Nonce, _protocolId, _protocolVersion, _gamePort,
            PlayerCount, MaxPlayers, _name, _appInfo, _fingerprint ?? ReadOnlySpan<byte>.Empty);
        if (len > datagram.Length * 4) return true;
        if (!TakeGlobal(_clock.NowMs)) return true;
        replySocket.Send(reply[..len], from);
        return true;
    }

    /// <summary>Global cap on responses per second (about 100/s sustained, burst 64), independent of source.</summary>
    private bool TakeGlobal(long nowMs)
    {
        long elapsed = nowMs - _globalLastMs;
        if (elapsed < 0) elapsed = 0;
        long add = elapsed / GlobalRefillMs;
        if (add > 0)
        {
            _globalTokens = (int)Math.Min(GlobalBurst, _globalTokens + add);
            _globalLastMs = nowMs;
        }
        if (_globalTokens <= 0) return false;
        _globalTokens--;
        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _socket?.Dispose();
    }
}
