using System;

namespace RedStrata.Net;

// Shared contracts between the transport (Transport/), handshake (Handshake/) and
// discovery (Discovery/) layers. Settled by the primary agent; builders do not change
// these signatures without coordination.

/// <summary>
/// First byte of every datagram. Ranges are reserved per layer so a socket can be shared:
/// 0x01–0x1F handshake, 0x20–0x3F transport, 0x40–0x4F discovery.
/// </summary>
public static class PacketTypes
{
    /// <summary>Lowest handshake packet type (inclusive).</summary>
    public const byte HandshakeFirst = 0x01;
    /// <summary>Highest handshake packet type (inclusive).</summary>
    public const byte HandshakeLast = 0x1F;
    /// <summary>Lowest transport packet type (inclusive).</summary>
    public const byte TransportFirst = 0x20;
    /// <summary>Highest transport packet type (inclusive).</summary>
    public const byte TransportLast = 0x3F;
    /// <summary>Lowest discovery packet type (inclusive).</summary>
    public const byte DiscoveryFirst = 0x40;
    /// <summary>Highest discovery packet type (inclusive).</summary>
    public const byte DiscoveryLast = 0x4F;

    /// <summary>True when the type byte belongs to the handshake range.</summary>
    public static bool IsHandshake(byte type) => type >= HandshakeFirst && type <= HandshakeLast;
    /// <summary>True when the type byte belongs to the transport range.</summary>
    public static bool IsTransport(byte type) => type >= TransportFirst && type <= TransportLast;
    /// <summary>True when the type byte belongs to the discovery range.</summary>
    public static bool IsDiscovery(byte type) => type >= DiscoveryFirst && type <= DiscoveryLast;
}

/// <summary>Delivery guarantees of a channel.</summary>
public enum ChannelKind : byte
{
    /// <summary>Fire-and-forget; may be lost, duplicated filtered, reordered.</summary>
    Unreliable = 0,
    /// <summary>May be lost; older-than-latest messages are dropped (state updates).</summary>
    UnreliableSequenced = 1,
    /// <summary>Delivered exactly once, any order.</summary>
    ReliableUnordered = 2,
    /// <summary>Delivered exactly once, in send order.</summary>
    ReliableOrdered = 3,
}

/// <summary>Why a connection ended or was refused. Sent on the wire as a byte.</summary>
public enum NetReason : byte
{
    /// <summary>No reason / still connected.</summary>
    None = 0,
    /// <summary>Peer closed the connection normally.</summary>
    Graceful = 1,
    /// <summary>No packets received within the timeout.</summary>
    Timeout = 2,
    /// <summary>Admission callback refused the connection.</summary>
    Rejected = 3,
    /// <summary>Malformed or unexpected packet.</summary>
    ProtocolError = 4,
    /// <summary>Protocol id or version mismatch.</summary>
    VersionMismatch = 5,
    /// <summary>Server at max connections.</summary>
    ServerFull = 6,
    /// <summary>Authentication or key verification failed.</summary>
    AuthFailed = 7,
    /// <summary>Removed by the host application.</summary>
    Kicked = 8,
    /// <summary>Local or remote host shutting down.</summary>
    Shutdown = 9,
    /// <summary>Handshake did not complete in time.</summary>
    HandshakeTimeout = 10,
}

/// <summary>Kind of an event returned by polling a server or client.</summary>
public enum NetEventType : byte
{
    /// <summary>No event.</summary>
    None = 0,
    /// <summary>A connection finished its handshake.</summary>
    Connected = 1,
    /// <summary>A connection ended; see <see cref="NetEvent.Reason"/>.</summary>
    Disconnected = 2,
    /// <summary>A complete application message arrived.</summary>
    Message = 3,
}

/// <summary>Opaque per-host connection handle. 0 is invalid.</summary>
public readonly record struct ConnectionId(uint Value)
{
    /// <summary>The invalid handle.</summary>
    public static ConnectionId None => default;
    /// <summary>True for a valid handle.</summary>
    public bool IsValid => Value != 0;
}

/// <summary>
/// One polled event. <see cref="Payload"/> refers to a buffer owned by the host and is
/// valid only until the next poll call on that host; copy it to keep it.
/// </summary>
public readonly struct NetEvent
{
    /// <summary>Creates an event.</summary>
    public NetEvent(NetEventType type, ConnectionId connection, byte channel, NetReason reason, ReadOnlyMemory<byte> payload)
    {
        Type = type;
        Connection = connection;
        Channel = channel;
        Reason = reason;
        Payload = payload;
    }

    /// <summary>Event kind.</summary>
    public NetEventType Type { get; }
    /// <summary>Connection the event concerns.</summary>
    public ConnectionId Connection { get; }
    /// <summary>Channel index for messages.</summary>
    public byte Channel { get; }
    /// <summary>Reason for disconnects.</summary>
    public NetReason Reason { get; }
    /// <summary>Message bytes (messages) or connect payload (Connected, may be empty).</summary>
    public ReadOnlyMemory<byte> Payload { get; }
}

/// <summary>
/// Transport configuration shared by server and client. <see cref="Mtu"/>, <see cref="MaxMessageSize"/>
/// and <see cref="Channels"/> must be equal at both ends: a connection is closed with
/// <see cref="NetReason.ProtocolError"/> (or datagrams are dropped) when they differ.
/// </summary>
public sealed record NetConfig
{
    private static readonly ChannelKind[] DefaultChannels =
        [ChannelKind.ReliableOrdered, ChannelKind.Unreliable, ChannelKind.UnreliableSequenced, ChannelKind.ReliableUnordered];

    /// <summary>Never handed out and never written, so configurations that <c>with</c> makes may share it.</summary>
    private readonly ChannelKind[] _channels = DefaultChannels;

    /// <summary>Application protocol id; mismatching peers are refused with <see cref="NetReason.VersionMismatch"/>.</summary>
    public ulong ProtocolId { get; init; }
    /// <summary>Application protocol version.</summary>
    public uint ProtocolVersion { get; init; } = 1;
    /// <summary>
    /// Maximum datagram size including all headers (default 1200, safe for IPv6 and tunnels).
    /// Must be equal at both ends.
    /// </summary>
    public int Mtu { get; init; } = 1200;
    /// <summary>Largest application message after reassembly (default 1 MiB, hard cap 16 MiB). Must be equal at both ends.</summary>
    public int MaxMessageSize { get; init; } = 1 << 20;
    /// <summary>
    /// Channel layout; index is the channel id (max 32 channels). Must be equal at both ends. It is copied when it is set, and each
    /// read gives a new copy: writing into that changes nothing here.
    /// </summary>
    public ChannelKind[] Channels
    {
        get => (ChannelKind[])_channels.Clone();
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _channels = (ChannelKind[])value.Clone();
        }
    }

    /// <summary>Disconnect after this long without receiving anything.</summary>
    public int TimeoutMs { get; init; } = 10_000;
    /// <summary>Send a keep-alive after this long without sending data or a keep-alive.</summary>
    public int KeepAliveMs { get; init; } = 1_000;
    /// <summary>Handshake must complete within this time.</summary>
    public int HandshakeTimeoutMs { get; init; } = 5_000;
    /// <summary>Outgoing bandwidth budget per connection, bytes/second (0 = unlimited).</summary>
    public int SendBudgetBytesPerSecond { get; init; } = 512 * 1024;
    /// <summary>Maximum simultaneous connections (server only).</summary>
    public int MaxConnections { get; init; } = 64;
    /// <summary>Maximum application payload size of a connect request.</summary>
    public int MaxConnectPayload { get; init; } = 1024;

    /// <summary>Throws <see cref="ArgumentException"/> when a value is out of range.</summary>
    public void Validate()
    {
        if (Mtu < 576 || Mtu > 65_000) throw new ArgumentException("Mtu must be in [576, 65000].");
        if (MaxMessageSize < 1 || MaxMessageSize > 16 << 20) throw new ArgumentException("MaxMessageSize must be in [1, 16 MiB].");
        if (_channels.Length is 0 or > 32) throw new ArgumentException("Channels must have 1..32 entries.");
        if (TimeoutMs <= 0 || KeepAliveMs <= 0 || KeepAliveMs >= TimeoutMs) throw new ArgumentException("Require 0 < KeepAliveMs < TimeoutMs.");
        if (HandshakeTimeoutMs <= 0) throw new ArgumentException("HandshakeTimeoutMs must be positive.");
        if (SendBudgetBytesPerSecond < 0) throw new ArgumentException("SendBudgetBytesPerSecond must be >= 0.");
        if (MaxConnections < 1 || MaxConnections > 65_535) throw new ArgumentException("MaxConnections must be in [1, 65535].");
        if (MaxConnectPayload < 0 || MaxConnectPayload > 8192) throw new ArgumentException("MaxConnectPayload must be in [0, 8192].");
    }
}

/// <summary>
/// Per-session packet encryption produced by a completed handshake. The transport calls
/// <see cref="Seal"/>/<see cref="Open"/> for every data packet; <c>sequence</c>
/// is the transport's 64-bit packet sequence (unique per direction) and is used to build
/// the nonce, so it must never repeat for one key. Implementations: AEAD (secure) and
/// <see cref="NullPacketProtector"/> (loopback/tests only).
/// </summary>
public interface IPacketProtector : IDisposable
{
    /// <summary>Bytes added to each packet (16 for AES-GCM tag, 0 for null).</summary>
    int Overhead { get; }

    /// <summary>Encrypts <paramref name="plaintext"/> into <paramref name="destination"/> (length + Overhead); <paramref name="header"/> is authenticated, not encrypted.</summary>
    bool Seal(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> plaintext, Span<byte> destination, out int written);

    /// <summary>Authenticates and decrypts; returns false on tampering or bad length.</summary>
    bool Open(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> ciphertext, Span<byte> destination, out int written);
}

/// <summary>Pass-through protector with no security. Only for loopback and tests.</summary>
public sealed class NullPacketProtector : IPacketProtector
{
    /// <inheritdoc/>
    public int Overhead => 0;

    /// <inheritdoc/>
    public bool Seal(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> plaintext, Span<byte> destination, out int written)
    {
        if (destination.Length < plaintext.Length) { written = 0; return false; }
        plaintext.CopyTo(destination);
        written = plaintext.Length;
        return true;
    }

    /// <inheritdoc/>
    public bool Open(ulong sequence, ReadOnlySpan<byte> header, ReadOnlySpan<byte> ciphertext, Span<byte> destination, out int written)
    {
        if (destination.Length < ciphertext.Length) { written = 0; return false; }
        ciphertext.CopyTo(destination);
        written = ciphertext.Length;
        return true;
    }

    /// <inheritdoc/>
    public void Dispose() { }
}

/// <summary>Sink for datagrams a handshake wants to send.</summary>
public interface IHandshakeOutput
{
    /// <summary>Sends one handshake datagram (first byte in the handshake range).</summary>
    void Send(in NetAddress to, ReadOnlySpan<byte> datagram);
}

/// <summary>State of a handshake after processing input.</summary>
public enum HandshakeStatus : byte
{
    /// <summary>More round trips needed (or datagram ignored).</summary>
    Pending = 0,
    /// <summary>Completed; <see cref="HandshakeResult.Session"/> is set.</summary>
    Complete = 1,
    /// <summary>Failed; <see cref="HandshakeResult.Reason"/> is set.</summary>
    Failed = 2,
}

/// <summary>Outcome of a handshake step.</summary>
public readonly struct HandshakeResult
{
    private HandshakeResult(HandshakeStatus status, NetReason reason, HandshakeSession? session)
    {
        Status = status;
        Reason = reason;
        Session = session;
    }

    /// <summary>Status.</summary>
    public HandshakeStatus Status { get; }
    /// <summary>Failure reason when <see cref="Status"/> is Failed.</summary>
    public NetReason Reason { get; }
    /// <summary>The established session when <see cref="Status"/> is Complete.</summary>
    public HandshakeSession? Session { get; }

    /// <summary>Still in progress.</summary>
    public static HandshakeResult Pending => default;
    /// <summary>Completed with a session.</summary>
    public static HandshakeResult Complete(HandshakeSession session) => new(HandshakeStatus.Complete, NetReason.None, session);
    /// <summary>Failed with a reason.</summary>
    public static HandshakeResult Failed(NetReason reason) => new(HandshakeStatus.Failed, reason, null);
}

/// <summary>Result of a successful handshake, handed to the transport.</summary>
public sealed class HandshakeSession
{
    /// <summary>Creates a session.</summary>
    public HandshakeSession(NetAddress peer, ulong sessionToken, IPacketProtector send, IPacketProtector receive, ReadOnlyMemory<byte> peerIdentity, ReadOnlyMemory<byte> connectPayload)
    {
        Peer = peer;
        SessionToken = sessionToken;
        SendProtector = send;
        ReceiveProtector = receive;
        PeerIdentity = peerIdentity;
        ConnectPayload = connectPayload;
    }

    /// <summary>Remote address.</summary>
    public NetAddress Peer { get; }
    /// <summary>Random 64-bit token carried in every transport packet header to bind packets to the session.</summary>
    public ulong SessionToken { get; }
    /// <summary>Protector for outgoing packets (own direction key).</summary>
    public IPacketProtector SendProtector { get; }
    /// <summary>Protector for incoming packets (peer direction key).</summary>
    public IPacketProtector ReceiveProtector { get; }
    /// <summary>Peer's static identity (e.g. server public-key fingerprint; client identity if any). May be empty.</summary>
    public ReadOnlyMemory<byte> PeerIdentity { get; }
    /// <summary>
    /// 32 bytes that only the two ends of this session know, the same at both and new for each session; empty when the handshake makes
    /// none. A login that signs them proves something for this connection only: nobody in between can pass it on to another one.
    /// </summary>
    public ReadOnlyMemory<byte> Binding { get; init; }
    /// <summary>Application connect payload sent by the client (server side), empty on the client side.</summary>
    public ReadOnlyMemory<byte> ConnectPayload { get; }
}

/// <summary>Server half of a handshake. Called from the network thread only.</summary>
public interface IServerHandshake
{
    /// <summary>Processes a handshake datagram from <paramref name="from"/> (stateless until the client proves address ownership).</summary>
    HandshakeResult Process(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs, IHandshakeOutput output);

    /// <summary>Expires pending state older than the handshake timeout.</summary>
    void Update(long nowMs);
}

/// <summary>Client half of a handshake toward one server. Called from the network thread only.</summary>
public interface IClientHandshake
{
    /// <summary>Sends the first datagram.</summary>
    void Start(long nowMs, IHandshakeOutput output);

    /// <summary>Processes a handshake datagram from the server.</summary>
    HandshakeResult Process(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs, IHandshakeOutput output);

    /// <summary>Retransmits on a timer; returns Failed(HandshakeTimeout) when giving up.</summary>
    HandshakeResult Update(long nowMs, IHandshakeOutput output);
}
