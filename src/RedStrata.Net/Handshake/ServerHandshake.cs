using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using RedStrata.Net.Security;

namespace RedStrata.Net.Handshake;

/// <summary>
/// Server side of the stateless-cookie handshake. Creates no state until a valid cookie is echoed back.
/// </summary>
public sealed partial class ServerHandshake : IServerHandshake
{
    private const int ServerRandomOffset = 2;
    private const int ServerEphOffset = 34;
    private const int ServerStaticOffset = 98;
    private const int ServerSigOffset = 162;
    private const int ClientRandomOffset = 14;
    private const int ClientPubOffset = 46;

    private readonly NetConfig _config;
    private readonly ICryptoProvider _crypto;
    private readonly ISigningKey _identity;
    private readonly Func<NetAddress, ReadOnlyMemory<byte>, NetReason> _admission;
    private readonly CookieJar _cookies = new();
    private readonly PendingTable _pending = new();
    private readonly HandshakeRateLimiter _limiter = new();

    /// <summary>Creates a server handshake endpoint.</summary>
    /// <param name="config">Network configuration (protocol id/version, timeouts, payload bound).</param>
    /// <param name="crypto">Crypto provider.</param>
    /// <param name="serverIdentity">Long-term signing key; its public key is sent in ServerHello.</param>
    /// <param name="admission">Called with the client address and connect payload; returns None to admit.</param>
    public ServerHandshake(NetConfig config, ICryptoProvider crypto, ISigningKey serverIdentity,
        Func<NetAddress, ReadOnlyMemory<byte>, NetReason> admission)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _identity = serverIdentity ?? throw new ArgumentNullException(nameof(serverIdentity));
        _admission = admission ?? throw new ArgumentNullException(nameof(admission));
    }

    /// <inheritdoc />
    public HandshakeResult Process(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs, IHandshakeOutput output)
    {
        if (datagram.Length < 2)
        {
            return HandshakeResult.Pending;
        }

        if (datagram[1] != HandshakeWire.Version)
        {
            if (datagram[0] == HandshakeWire.TypeClientHello || datagram[0] == HandshakeWire.TypeClientHelloCookie)
            {
                SendPlainReject(from, output, NetReason.VersionMismatch);
            }

            return HandshakeResult.Pending;
        }

        switch (datagram[0])
        {
            case HandshakeWire.TypeClientHello:
                return OnClientHello(from, datagram, nowMs, output);
            case HandshakeWire.TypeClientHelloCookie:
                return OnClientHelloCookie(from, datagram, nowMs, output);
            case HandshakeWire.TypeClientFinish:
                return OnClientFinish(from, datagram, output);
            default:
                return HandshakeResult.Pending;
        }
    }

    /// <inheritdoc />
    public void Update(long nowMs) => _pending.Expire(nowMs, _config.HandshakeTimeoutMs);

    private HandshakeResult OnClientHello(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs, IHandshakeOutput output)
    {
        if (datagram.Length != HandshakeWire.MinHelloSize)
        {
            return HandshakeResult.Pending;
        }

        NetReason check = CheckHelloHeader(datagram);
        if (check != NetReason.None)
        {
            SendPlainReject(from, output, check);
            return HandshakeResult.Failed(check);
        }

        Span<byte> cookie = stackalloc byte[HandshakeWire.CookieSize];
        _cookies.Make(_crypto, from, datagram.Slice(ClientRandomOffset, HandshakeWire.RandomSize), nowMs, cookie);
        SendCookieReply(from, cookie, output);
        return HandshakeResult.Pending;
    }

    private HandshakeResult OnClientHelloCookie(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs, IHandshakeOutput output)
    {
        if (datagram.Length != HandshakeWire.MinHelloSize)
        {
            return HandshakeResult.Pending;
        }

        NetReason check = CheckHelloHeader(datagram);
        if (check != NetReason.None)
        {
            SendPlainReject(from, output, check);
            return HandshakeResult.Failed(check);
        }

        if (datagram[HandshakeWire.CookieLenOffset] != HandshakeWire.CookieSize)
        {
            return HandshakeResult.Pending;
        }

        if (!_limiter.TryAcquire(from, nowMs))
        {
            return HandshakeResult.Pending;
        }

        ReadOnlySpan<byte> clientRandom = datagram.Slice(ClientRandomOffset, HandshakeWire.RandomSize);
        ReadOnlySpan<byte> cookie = datagram.Slice(HandshakeWire.CookieLenOffset + 1, HandshakeWire.CookieSize);
        if (!_cookies.Validate(_crypto, from, clientRandom, cookie, nowMs))
        {
            Span<byte> fresh = stackalloc byte[HandshakeWire.CookieSize];
            _cookies.Make(_crypto, from, clientRandom, nowMs, fresh);
            SendCookieReply(from, fresh, output);
            return HandshakeResult.Pending;
        }

        PendingKey key = MakeKey(from, clientRandom);
        PendingEntry? existing = _pending.Get(key);
        if (existing is not null)
        {
            output.Send(from, existing.ServerHello);
            return HandshakeResult.Pending;
        }

        return CreatePending(key, from, datagram, nowMs, output);
    }

    private HandshakeResult CreatePending(PendingKey key, in NetAddress from, ReadOnlySpan<byte> hello, long nowMs, IHandshakeOutput output)
    {
        ReadOnlySpan<byte> clientRandom = hello.Slice(ClientRandomOffset, HandshakeWire.RandomSize);
        ReadOnlySpan<byte> clientPub = hello.Slice(ClientPubOffset, HandshakeWire.PublicKeySize);

        using IKeyAgreement agreement = _crypto.CreateKeyAgreement();
        Span<byte> shared = stackalloc byte[HandshakeWire.DigestSize];
        if (!agreement.Agree(clientPub, shared))
        {
            CryptographicOperations.ZeroMemory(shared);
            SendPlainReject(from, output, NetReason.ProtocolError);
            return HandshakeResult.Failed(NetReason.ProtocolError);
        }

        byte[] serverHello = new byte[HandshakeWire.ServerHelloSize];
        serverHello[0] = HandshakeWire.TypeServerHello;
        serverHello[1] = HandshakeWire.Version;
        RandomNumberGenerator.Fill(serverHello.AsSpan(ServerRandomOffset, HandshakeWire.RandomSize));
        agreement.PublicKey.CopyTo(serverHello.AsSpan(ServerEphOffset, HandshakeWire.PublicKeySize));
        _identity.PublicKey.CopyTo(serverHello.AsSpan(ServerStaticOffset, HandshakeWire.PublicKeySize));

        // Signature data: H1 || serverRandom || serverEphPub || serverStaticPub (32 + 160 bytes).
        Span<byte> sigData = stackalloc byte[HandshakeWire.DigestSize + HandshakeWire.RandomSize + 2 * HandshakeWire.PublicKeySize];
        _crypto.Sha256(hello, sigData.Slice(0, HandshakeWire.DigestSize));
        serverHello.AsSpan(ServerRandomOffset, sigData.Length - HandshakeWire.DigestSize)
            .CopyTo(sigData.Slice(HandshakeWire.DigestSize));
        int signed = _identity.Sign(sigData, serverHello.AsSpan(ServerSigOffset, HandshakeWire.SignatureSize));
        if (signed != HandshakeWire.SignatureSize)
        {
            CryptographicOperations.ZeroMemory(shared);
            return HandshakeResult.Failed(NetReason.ProtocolError);
        }

        Span<byte> salt = stackalloc byte[HandshakeWire.RandomSize * 2];
        clientRandom.CopyTo(salt);
        serverHello.AsSpan(ServerRandomOffset, HandshakeWire.RandomSize).CopyTo(salt.Slice(HandshakeWire.RandomSize));
        HandshakeKeys keys = HandshakeKeys.Derive(_crypto, shared, salt);
        CryptographicOperations.ZeroMemory(shared);

        byte[] transcript2 = ComputeTranscript2(hello, serverHello);
        var entry = new PendingEntry(keys, transcript2, serverHello, clientPub.ToArray(), nowMs);
        _pending.Add(key, entry, HandshakeWire.PendingLimit);
        output.Send(from, serverHello);
        return HandshakeResult.Pending;
    }

    private HandshakeResult OnClientFinish(in NetAddress from, ReadOnlySpan<byte> datagram, IHandshakeOutput output)
    {
        if (datagram.Length < HandshakeWire.ClientFinishFixedSize)
        {
            return HandshakeResult.Pending;
        }

        int ctLen = BinaryPrimitives.ReadUInt16LittleEndian(datagram.Slice(34, 2));
        if (ctLen > _config.MaxConnectPayload || datagram.Length != HandshakeWire.ClientFinishFixedSize + ctLen)
        {
            return HandshakeResult.Pending;
        }

        ReadOnlySpan<byte> clientRandom = datagram.Slice(2, HandshakeWire.RandomSize);
        PendingEntry? entry = _pending.Get(MakeKey(from, clientRandom));
        if (entry is null)
        {
            return HandshakeResult.Pending;
        }

        ReadOnlySpan<byte> mac = datagram.Slice(52 + ctLen, HandshakeWire.MacSize);
        Span<byte> expected = stackalloc byte[HandshakeWire.MacSize];
        _crypto.HmacSha256(entry.Keys.FinishKey, entry.Transcript2, expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, mac))
        {
            return HandshakeResult.Pending;
        }

        if (entry.Done)
        {
            if (entry.Reply is not null)
            {
                output.Send(from, entry.Reply);
            }

            return HandshakeResult.Pending;
        }

        byte[] payload = new byte[ctLen];
        if (!OpenPayload(entry, datagram.Slice(36, ctLen), datagram.Slice(36 + ctLen, HandshakeWire.TagSize), payload))
        {
            return HandshakeResult.Pending;
        }

        ReadOnlyMemory<byte> payloadMemory = payload;
        NetReason reason = _admission(from, payloadMemory);
        if (reason != NetReason.None)
        {
            byte[] reject = SealReject(entry, (byte)reason);
            entry.Reject(reject);
            output.Send(from, reject);
            return HandshakeResult.Failed(reason);
        }

        return Admit(from, entry, payloadMemory, output);
    }

}
