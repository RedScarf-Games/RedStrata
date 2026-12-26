using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using RedStrata.Net;
using RedStrata.Net.Security;

namespace RedStrata.Net.Handshake;

/// <summary>
/// Client side of the RedStrata handshake. Sends ClientHello, answers the stateless cookie,
/// verifies the server's signed ServerHello against the trust store, sends the sealed ClientFinish
/// and completes on ServerAccept. Only datagrams from the configured server address are considered.
/// </summary>
public sealed class ClientHandshake : IClientHandshake
{
    private enum State { Idle, HelloSent, CookieSent, FinishSent, Finished }

    private const int ServerRandomLength = 32;
    private const int SignedBodyLength = 160; // serverRandom || ephPub || staticPub

    private readonly NetConfig _config;
    private readonly ICryptoProvider _crypto;
    private readonly NetAddress _server;
    private readonly ITrustStore _trust;
    private readonly byte[] _payload;
    private readonly byte[] _random = new byte[HandshakeWire.RandomSize];
    private readonly byte[] _publicKey = new byte[HandshakeWire.PublicKeySize];
    private readonly byte[] _h1 = new byte[HandshakeWire.DigestSize];
    private readonly byte[] _transcript = new byte[HandshakeWire.DigestSize];
    private readonly byte[] _serverKey = new byte[HandshakeWire.PublicKeySize];

    private State _state = State.Idle;
    private HandshakeResult _result = HandshakeResult.Pending;
    private IKeyAgreement? _agreement;
    private HandshakeKeys? _keys;
    private byte[]? _helloCookie;
    private byte[]? _lastSent;
    private long _deadlineMs;
    private bool _hasHint;
    private NetReason _hintReason;
    private long _nextSendMs;
    private int _retransmitMs;

    /// <summary>Creates a client handshake toward <paramref name="server"/>.</summary>
    /// <param name="config">Engine configuration; supplies timeouts and payload limits.</param>
    /// <param name="crypto">Crypto provider for key agreement, signatures and AEAD.</param>
    /// <param name="server">Address of the server being contacted.</param>
    /// <param name="trust">Trust store used to verify the server's identity key.</param>
    /// <param name="connectPayload">Opaque payload sent sealed in ClientFinish; must fit MaxConnectPayload.</param>
    public ClientHandshake(NetConfig config, ICryptoProvider crypto, NetAddress server, ITrustStore trust, ReadOnlyMemory<byte> connectPayload)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(crypto);
        ArgumentNullException.ThrowIfNull(trust);
        if (connectPayload.Length > config.MaxConnectPayload)
        {
            throw new ArgumentOutOfRangeException(nameof(connectPayload), "Connect payload exceeds MaxConnectPayload.");
        }

        _config = config;
        _crypto = crypto;
        _server = server;
        _trust = trust;
        _payload = connectPayload.ToArray();
    }

    /// <inheritdoc />
    public void Start(long nowMs, IHandshakeOutput output)
    {
        if (_state != State.Idle)
        {
            return;
        }

        RandomNumberGenerator.Fill(_random);
        _agreement = _crypto.CreateKeyAgreement();
        _agreement.PublicKey.CopyTo(_publicKey);

        byte[] hello = new byte[HandshakeWire.MinHelloSize];
        HandshakeWire.WriteHello(hello, HandshakeWire.TypeClientHello, _config.ProtocolId, _config.ProtocolVersion,
            _random, _publicKey, ReadOnlySpan<byte>.Empty);
        _state = State.HelloSent;
        _deadlineMs = nowMs + _config.HandshakeTimeoutMs;
        ResetRetransmit(nowMs);
        Transmit(output, hello);
    }

    /// <inheritdoc />
    public HandshakeResult Process(in NetAddress from, ReadOnlySpan<byte> datagram, long nowMs, IHandshakeOutput output)
    {
        if (_state == State.Finished)
        {
            return _result;
        }
        if (_state == State.Idle || !from.Equals(_server) || datagram.Length < 2)
        {
            return HandshakeResult.Pending;
        }

        byte type = datagram[0];
        if (type == HandshakeWire.TypeReject)
        {
            // A plain reject is unauthenticated (keys do not exist yet), so an off-path sender could forge it.
            // It is therefore only a hint: it is recorded and reported if the attempt times out, but it never
            // aborts the attempt. Once ServerHello has been accepted, only SealedReject counts.
            if (datagram.Length == HandshakeWire.RejectSize
                && (_state == State.HelloSent || _state == State.CookieSent)
                && datagram[2] >= (byte)NetReason.Rejected && datagram[2] <= (byte)NetReason.HandshakeTimeout)
            {
                _hasHint = true;
                _hintReason = (NetReason)datagram[2];
            }
            return HandshakeResult.Pending;
        }
        if (datagram[1] != HandshakeWire.Version)
        {
            return HandshakeResult.Pending;
        }

        switch (type)
        {
            case HandshakeWire.TypeCookie:
                return OnCookie(datagram, nowMs, output);
            case HandshakeWire.TypeServerHello:
                return OnServerHello(datagram, nowMs, output);
            case HandshakeWire.TypeServerAccept:
                return OnServerAccept(datagram);
            case HandshakeWire.TypeSealedReject:
                return OnSealedReject(datagram);
            default:
                return HandshakeResult.Pending;
        }
    }

    /// <inheritdoc />
    public HandshakeResult Update(long nowMs, IHandshakeOutput output)
    {
        if (_state == State.Finished)
        {
            return _result;
        }
        if (_state == State.Idle)
        {
            return HandshakeResult.Pending;
        }
        if (nowMs >= _deadlineMs)
        {
            return Fail(_hasHint ? _hintReason : NetReason.HandshakeTimeout);
        }
        if (nowMs >= _nextSendMs && _lastSent is not null)
        {
            _retransmitMs = Math.Min(_retransmitMs * 2, HandshakeWire.RetransmitMaxMs);
            _nextSendMs = nowMs + _retransmitMs;
            output.Send(_server, _lastSent);
        }
        return HandshakeResult.Pending;
    }

    private HandshakeResult OnCookie(ReadOnlySpan<byte> d, long nowMs, IHandshakeOutput output)
    {
        // Only the first Cookie answering our ClientHello is valid; a late or replayed one must not reset the transcript.
        if (_state != State.HelloSent || d.Length != HandshakeWire.CookieReplySize || d[2] != HandshakeWire.CookieSize)
        {
            return HandshakeResult.Pending;
        }

        byte[] hello = new byte[HandshakeWire.MinHelloSize];
        HandshakeWire.WriteHello(hello, HandshakeWire.TypeClientHelloCookie, _config.ProtocolId, _config.ProtocolVersion,
            _random, _publicKey, d.Slice(3, HandshakeWire.CookieSize));
        _crypto.Sha256(hello, _h1);
        _helloCookie = hello;
        _state = State.CookieSent;
        ResetRetransmit(nowMs);
        Transmit(output, hello);
        return HandshakeResult.Pending;
    }

    private HandshakeResult OnServerHello(ReadOnlySpan<byte> d, long nowMs, IHandshakeOutput output)
    {
        if (_state != State.CookieSent || _helloCookie is null || d.Length != HandshakeWire.ServerHelloSize)
        {
            return HandshakeResult.Pending;
        }

        ReadOnlySpan<byte> serverRandom = d.Slice(2, ServerRandomLength);
        ReadOnlySpan<byte> ephPub = d.Slice(34, HandshakeWire.PublicKeySize);
        ReadOnlySpan<byte> staticPub = d.Slice(98, HandshakeWire.PublicKeySize);
        ReadOnlySpan<byte> sig = d.Slice(162, HandshakeWire.SignatureSize);

        // Signed data: H1 || serverRandom || serverEphPub || serverStaticPub.
        byte[] signed = new byte[HandshakeWire.DigestSize + SignedBodyLength];
        _h1.CopyTo(signed, 0);
        d.Slice(2, SignedBodyLength).CopyTo(signed.AsSpan(HandshakeWire.DigestSize));
        if (!_crypto.Verify(staticPub, signed, sig))
        {
            return Fail(NetReason.AuthFailed);
        }
        if (!_trust.IsTrusted(_server, staticPub))
        {
            return Fail(NetReason.AuthFailed);
        }

        byte[] secret = new byte[HandshakeWire.DigestSize];
        bool agreed = _agreement!.Agree(ephPub, secret);
        if (!agreed)
        {
            CryptographicOperations.ZeroMemory(secret);
            return Fail(NetReason.ProtocolError);
        }

        byte[] salt = new byte[HandshakeWire.RandomSize + ServerRandomLength];
        _random.CopyTo(salt, 0);
        serverRandom.CopyTo(salt.AsSpan(HandshakeWire.RandomSize));
        HandshakeKeys keys = HandshakeKeys.Derive(_crypto, secret, salt);
        CryptographicOperations.ZeroMemory(secret);

        // Transcript H2 = SHA256(ClientHelloCookie datagram || ServerHello datagram).
        byte[] concat = new byte[_helloCookie.Length + d.Length];
        _helloCookie.CopyTo(concat, 0);
        d.CopyTo(concat.AsSpan(_helloCookie.Length));
        _crypto.Sha256(concat, _transcript);
        staticPub.CopyTo(_serverKey);

        // ClientFinish: header | clientRandom | ctLen | ct | tag | mac.
        int ctLen = _payload.Length;
        byte[] fin = new byte[84 + ctLen];
        fin[0] = HandshakeWire.TypeClientFinish;
        fin[1] = HandshakeWire.Version;
        _random.CopyTo(fin, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(fin.AsSpan(34), (ushort)ctLen);

        Span<byte> nonce = stackalloc byte[HandshakeWire.NonceSize];
        HandshakeWire.BuildHandshakeNonce(keys.HandshakeClientToServer.AsSpan(16, 4), nonce);
        using (IAead aead = HandshakeKeys.CreateAead(_crypto, keys.HandshakeClientToServer))
        {
            aead.Seal(nonce, _transcript, _payload, fin.AsSpan(36, ctLen), fin.AsSpan(36 + ctLen, HandshakeWire.TagSize));
        }
        _crypto.HmacSha256(keys.FinishKey, _transcript, fin.AsSpan(52 + ctLen, HandshakeWire.MacSize));

        _keys = keys;
        _state = State.FinishSent;
        ResetRetransmit(nowMs);
        Transmit(output, fin);
        return HandshakeResult.Pending;
    }

    private HandshakeResult OnServerAccept(ReadOnlySpan<byte> d)
    {
        if (_state != State.FinishSent || _keys is null || d.Length != HandshakeWire.ServerAcceptSize)
        {
            return HandshakeResult.Pending;
        }

        Span<byte> plain = stackalloc byte[HandshakeWire.SessionTokenSize];
        if (!OpenFromServer(d.Slice(2, HandshakeWire.SessionTokenSize), d.Slice(10, HandshakeWire.TagSize), plain))
        {
            return HandshakeResult.Pending;
        }

        HandshakeKeys keys = _keys;
        ulong token = BinaryPrimitives.ReadUInt64LittleEndian(plain);
        IPacketProtector send = new AeadPacketProtector(HandshakeKeys.CreateAead(_crypto, keys.ClientToServer), keys.ClientToServer.AsSpan(16, 4));
        IPacketProtector receive = new AeadPacketProtector(HandshakeKeys.CreateAead(_crypto, keys.ServerToClient), keys.ServerToClient.AsSpan(16, 4));
        var session = new HandshakeSession(_server, token, send, receive, _serverKey, _payload) { Binding = keys.Binding };
        Finish();
        _result = HandshakeResult.Complete(session);
        _state = State.Finished;
        return _result;
    }

    private HandshakeResult OnSealedReject(ReadOnlySpan<byte> d)
    {
        if (_state != State.FinishSent || _keys is null || d.Length != HandshakeWire.SealedRejectSize)
        {
            return HandshakeResult.Pending;
        }

        Span<byte> plain = stackalloc byte[1];
        if (!OpenFromServer(d.Slice(2, 1), d.Slice(3, HandshakeWire.TagSize), plain))
        {
            return HandshakeResult.Pending;
        }
        return Fail((NetReason)plain[0]);
    }

    private bool OpenFromServer(ReadOnlySpan<byte> ct, ReadOnlySpan<byte> tag, Span<byte> plain)
    {
        byte[] keyDir = _keys!.HandshakeServerToClient;
        Span<byte> nonce = stackalloc byte[HandshakeWire.NonceSize];
        HandshakeWire.BuildHandshakeNonce(keyDir.AsSpan(16, 4), nonce);
        using IAead aead = HandshakeKeys.CreateAead(_crypto, keyDir);
        return aead.Open(nonce, _transcript, ct, tag, plain);
    }

    private HandshakeResult Fail(NetReason reason)
    {
        Finish();
        _result = HandshakeResult.Failed(reason);
        _state = State.Finished;
        return _result;
    }

    private void Finish()
    {
        _keys?.Clear();
        _keys = null;
        _agreement?.Dispose();
        _agreement = null;
        _lastSent = null;
    }

    private void ResetRetransmit(long nowMs)
    {
        _retransmitMs = HandshakeWire.RetransmitInitialMs;
        _nextSendMs = nowMs + _retransmitMs;
    }

    private void Transmit(IHandshakeOutput output, byte[] datagram)
    {
        _lastSent = datagram;
        output.Send(_server, datagram);
    }
}
