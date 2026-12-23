using System;
using System.Buffers.Binary;

namespace RedStrata.Net.Handshake;

/// <summary>
/// Handshake wire constants and layout. Every handshake datagram is [type:1][version:1][body].
/// Integers are little-endian. Hello datagrams are zero-padded to <see cref="MinHelloSize"/> bytes.
/// </summary>
internal static class HandshakeWire
{
    public const byte Version = 1;

    public const byte TypeClientHello = 0x01;
    public const byte TypeCookie = 0x02;
    public const byte TypeClientHelloCookie = 0x03;
    public const byte TypeServerHello = 0x04;
    public const byte TypeClientFinish = 0x05;
    public const byte TypeServerAccept = 0x06;
    public const byte TypeReject = 0x07;
    public const byte TypeSealedReject = 0x08;

    public const int RandomSize = 32;
    public const int PublicKeySize = 64;
    public const int SignatureSize = 64;
    public const int DigestSize = 32;
    public const int TagSize = 16;
    public const int MacSize = 32;
    public const int CookieSize = 40;
    public const int SessionTokenSize = 8;
    public const int NonceSize = 12;

    /// <summary>Minimum (and padded) size of ClientHello and ClientHelloCookie datagrams.</summary>
    public const int MinHelloSize = 1000;
    /// <summary>type, version, protocolId, protocolVersion, clientRandom, clientPublicKey.</summary>
    public const int HelloBodySize = 2 + 8 + 4 + RandomSize + PublicKeySize;
    /// <summary>Offset of the cookie length byte in ClientHelloCookie.</summary>
    public const int CookieLenOffset = HelloBodySize;
    /// <summary>Unpadded ClientHelloCookie size.</summary>
    public const int HelloCookieBodySize = HelloBodySize + 1 + CookieSize;
    public const int CookieReplySize = 2 + 1 + CookieSize;
    public const int ServerHelloSize = 2 + RandomSize + PublicKeySize + PublicKeySize + SignatureSize;
    /// <summary>ClientFinish without ciphertext: header, random, length, tag, mac.</summary>
    public const int ClientFinishFixedSize = 2 + RandomSize + 2 + TagSize + MacSize;
    public const int ServerAcceptSize = 2 + SessionTokenSize + TagSize;
    public const int RejectSize = 3;
    public const int SealedRejectSize = 2 + 1 + TagSize;

    /// <summary>Cookie validity window.</summary>
    public const long CookieLifetimeMs = 60_000;
    /// <summary>Interval after which the cookie secret rotates (the previous secret is still accepted).</summary>
    public const long CookieRotateMs = 30_000;
    /// <summary>Maximum number of half-open server handshakes.</summary>
    public const int PendingLimit = 1024;
    public const int RetransmitInitialMs = 250;
    public const int RetransmitMaxMs = 1000;

    /// <summary>Writes a ClientHello (type 0x01) or ClientHelloCookie (type 0x03) padded to <see cref="MinHelloSize"/>.</summary>
    public static int WriteHello(Span<byte> destination, byte type, ulong protocolId, uint protocolVersion,
        ReadOnlySpan<byte> random, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> cookie)
    {
        destination[0] = type;
        destination[1] = Version;
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(2), protocolId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(10), protocolVersion);
        random.CopyTo(destination.Slice(14, RandomSize));
        publicKey.CopyTo(destination.Slice(14 + RandomSize, PublicKeySize));
        int used = HelloBodySize;
        if (type == TypeClientHelloCookie)
        {
            destination[CookieLenOffset] = (byte)cookie.Length;
            cookie.CopyTo(destination.Slice(CookieLenOffset + 1, cookie.Length));
            used = HelloCookieBodySize;
        }
        destination.Slice(used, MinHelloSize - used).Clear();
        return MinHelloSize;
    }

    /// <summary>Writes a plain reject: [type][version][reason].</summary>
    public static int WriteReject(Span<byte> destination, byte reason)
    {
        destination[0] = TypeReject;
        destination[1] = Version;
        destination[2] = reason;
        return RejectSize;
    }

    /// <summary>Builds a 12-byte AEAD nonce from a 4-byte salt followed by zeros (handshake messages use one nonce per key).</summary>
    public static void BuildHandshakeNonce(ReadOnlySpan<byte> salt4, Span<byte> nonce12)
    {
        salt4.CopyTo(nonce12);
        nonce12.Slice(4, 8).Clear();
    }
}
