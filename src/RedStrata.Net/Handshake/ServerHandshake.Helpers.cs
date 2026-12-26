using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using RedStrata.Net.Security;

namespace RedStrata.Net.Handshake;

public sealed partial class ServerHandshake
{
    private const int ProtocolIdOffset = 2;
    private const int ProtocolVersionOffset = 10;

    private NetReason CheckHelloHeader(ReadOnlySpan<byte> hello)
    {
        if (BinaryPrimitives.ReadUInt64LittleEndian(hello.Slice(ProtocolIdOffset, 8)) != _config.ProtocolId)
        {
            return NetReason.ProtocolError;
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(hello.Slice(ProtocolVersionOffset, 4)) != _config.ProtocolVersion)
        {
            return NetReason.VersionMismatch;
        }

        return NetReason.None;
    }

    private static void SendCookieReply(in NetAddress from, ReadOnlySpan<byte> cookie, IHandshakeOutput output)
    {
        Span<byte> reply = stackalloc byte[HandshakeWire.CookieReplySize];
        reply[0] = HandshakeWire.TypeCookie;
        reply[1] = HandshakeWire.Version;
        reply[2] = HandshakeWire.CookieSize;
        cookie.CopyTo(reply.Slice(3));
        output.Send(from, reply);
    }

    private static void SendPlainReject(in NetAddress from, IHandshakeOutput output, NetReason reason)
    {
        Span<byte> reject = stackalloc byte[HandshakeWire.RejectSize];
        HandshakeWire.WriteReject(reject, (byte)reason);
        output.Send(from, reject);
    }

    /// <summary>H2 = SHA256(ClientHelloCookie datagram || ServerHello datagram).</summary>
    private byte[] ComputeTranscript2(ReadOnlySpan<byte> hello, ReadOnlySpan<byte> serverHello)
    {
        byte[] joined = new byte[hello.Length + serverHello.Length];
        hello.CopyTo(joined);
        serverHello.CopyTo(joined.AsSpan(hello.Length));
        byte[] digest = new byte[HandshakeWire.DigestSize];
        _crypto.Sha256(joined, digest);
        return digest;
    }

    private static PendingKey MakeKey(in NetAddress from, ReadOnlySpan<byte> clientRandom)
    {
        return new PendingKey(
            from,
            BinaryPrimitives.ReadUInt64LittleEndian(clientRandom.Slice(0, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(clientRandom.Slice(8, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(clientRandom.Slice(16, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(clientRandom.Slice(24, 8)));
    }

    private bool OpenPayload(PendingEntry entry, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, Span<byte> plaintext)
    {
        byte[] key = entry.Keys.HandshakeClientToServer;
        Span<byte> nonce = stackalloc byte[HandshakeWire.NonceSize];
        HandshakeWire.BuildHandshakeNonce(key.AsSpan(HandshakeKeys.DirectionSize - 4, 4), nonce);
        using IAead aead = HandshakeKeys.CreateAead(_crypto, key);
        return aead.Open(nonce, entry.Transcript2, ciphertext, tag, plaintext);
    }

    private byte[] SealReject(PendingEntry entry, byte reason)
    {
        byte[] reject = new byte[HandshakeWire.SealedRejectSize];
        reject[0] = HandshakeWire.TypeSealedReject;
        reject[1] = HandshakeWire.Version;
        byte[] key = entry.Keys.HandshakeServerToClient;
        Span<byte> nonce = stackalloc byte[HandshakeWire.NonceSize];
        HandshakeWire.BuildHandshakeNonce(key.AsSpan(HandshakeKeys.DirectionSize - 4, 4), nonce);
        ReadOnlySpan<byte> plaintext = stackalloc byte[1] { reason };
        using IAead aead = HandshakeKeys.CreateAead(_crypto, key);
        aead.Seal(nonce, entry.Transcript2, plaintext, reject.AsSpan(2, 1), reject.AsSpan(3, HandshakeWire.TagSize));
        return reject;
    }

    private HandshakeResult Admit(in NetAddress from, PendingEntry entry, ReadOnlyMemory<byte> payload, IHandshakeOutput output)
    {
        Span<byte> tokenBytes = stackalloc byte[HandshakeWire.SessionTokenSize];
        RandomNumberGenerator.Fill(tokenBytes);
        ulong token = BinaryPrimitives.ReadUInt64LittleEndian(tokenBytes);

        byte[] s2c = entry.Keys.HandshakeServerToClient;
        byte[] reply = new byte[HandshakeWire.ServerAcceptSize];
        reply[0] = HandshakeWire.TypeServerAccept;
        reply[1] = HandshakeWire.Version;
        Span<byte> nonce = stackalloc byte[HandshakeWire.NonceSize];
        HandshakeWire.BuildHandshakeNonce(s2c.AsSpan(HandshakeKeys.DirectionSize - 4, 4), nonce);
        using (IAead handshakeAead = HandshakeKeys.CreateAead(_crypto, s2c))
        {
            handshakeAead.Seal(nonce, entry.Transcript2, tokenBytes,
                reply.AsSpan(2, HandshakeWire.SessionTokenSize), reply.AsSpan(10, HandshakeWire.TagSize));
        }

        entry.Reply = reply;
        entry.Done = true;
        output.Send(from, reply);

        IAead sendAead = HandshakeKeys.CreateAead(_crypto, entry.Keys.ServerToClient);
        IAead receiveAead = HandshakeKeys.CreateAead(_crypto, entry.Keys.ClientToServer);
        var send = new AeadPacketProtector(sendAead, entry.Keys.ServerToClient.AsSpan(HandshakeKeys.DirectionSize - 4, 4));
        var receive = new AeadPacketProtector(receiveAead, entry.Keys.ClientToServer.AsSpan(HandshakeKeys.DirectionSize - 4, 4));
        var session = new HandshakeSession(from, token, send, receive, entry.ClientPublicKey, payload) { Binding = entry.Keys.Binding };
        return HandshakeResult.Complete(session);
    }
}
