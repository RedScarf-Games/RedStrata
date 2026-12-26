using System;
using System.Security.Cryptography;
using RedStrata.Net.Security;

namespace RedStrata.Net.Handshake;

/// <summary>
/// Keys derived from the ECDH secret. Each 20-byte direction output is a 16-byte AES-128 key followed by a 4-byte nonce salt.
/// </summary>
internal sealed class HandshakeKeys
{
    public const int DirectionSize = 20;
    public const int FinishKeySize = 32;
    public const int BindingSize = 32;

    public byte[] ClientToServer { get; } = new byte[DirectionSize];
    public byte[] ServerToClient { get; } = new byte[DirectionSize];
    public byte[] HandshakeClientToServer { get; } = new byte[DirectionSize];
    public byte[] HandshakeServerToClient { get; } = new byte[DirectionSize];
    public byte[] FinishKey { get; } = new byte[FinishKeySize];

    /// <summary>See <see cref="HandshakeSession.Binding"/>. The session keeps it, so <see cref="Clear"/> leaves it alone.</summary>
    public byte[] Binding { get; } = new byte[BindingSize];

    /// <summary>Derives all handshake keys. <paramref name="salt64"/> is clientRandom || serverRandom.</summary>
    public static HandshakeKeys Derive(ICryptoProvider crypto, ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> salt64)
    {
        var keys = new HandshakeKeys();
        crypto.Hkdf(sharedSecret, salt64, "redstrata/1 c2s"u8, keys.ClientToServer);
        crypto.Hkdf(sharedSecret, salt64, "redstrata/1 s2c"u8, keys.ServerToClient);
        crypto.Hkdf(sharedSecret, salt64, "redstrata/1 hs c2s"u8, keys.HandshakeClientToServer);
        crypto.Hkdf(sharedSecret, salt64, "redstrata/1 hs s2c"u8, keys.HandshakeServerToClient);
        crypto.Hkdf(sharedSecret, salt64, "redstrata/1 finish"u8, keys.FinishKey);
        crypto.Hkdf(sharedSecret, salt64, "redstrata/1 binding"u8, keys.Binding);
        return keys;
    }

    /// <summary>Seals or opens one handshake message with a direction key. Caller disposes the returned AEAD.</summary>
    public static IAead CreateAead(ICryptoProvider crypto, ReadOnlySpan<byte> directionKey) =>
        crypto.CreateAead(directionKey.Slice(0, 16));

    /// <summary>Zeroes all secret material.</summary>
    public void Clear()
    {
        CryptographicOperations.ZeroMemory(ClientToServer);
        CryptographicOperations.ZeroMemory(ServerToClient);
        CryptographicOperations.ZeroMemory(HandshakeClientToServer);
        CryptographicOperations.ZeroMemory(HandshakeServerToClient);
        CryptographicOperations.ZeroMemory(FinishKey);
    }
}
