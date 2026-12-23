using System;
using System.Security.Cryptography;
using RedStrata.Net;

namespace RedStrata.Net.Security;

/// <summary>
/// Trusts exactly one server: the given address and a server key whose SHA-256 fingerprint matches the pin.
/// </summary>
public sealed class PinnedTrustStore : ITrustStore
{
    private readonly ICryptoProvider _crypto;
    private readonly NetAddress _server;
    private readonly byte[] _fingerprint = new byte[32];

    /// <summary>Creates a pin for <paramref name="server"/>. <paramref name="fingerprint32"/> is SHA-256 of the 64-byte server key.</summary>
    public PinnedTrustStore(ICryptoProvider crypto, NetAddress server, ReadOnlySpan<byte> fingerprint32)
    {
        if (crypto is null) throw new ArgumentNullException(nameof(crypto));
        if (fingerprint32.Length != 32) throw new ArgumentException("Fingerprint must be 32 bytes.", nameof(fingerprint32));
        _crypto = crypto;
        _server = server;
        fingerprint32.CopyTo(_fingerprint);
    }

    /// <summary>Computes the SHA-256 fingerprint of a 64-byte public key.</summary>
    public static byte[] Fingerprint(ICryptoProvider crypto, ReadOnlySpan<byte> serverKey64)
    {
        var digest = new byte[32];
        crypto.Sha256(serverKey64, digest);
        return digest;
    }

    /// <inheritdoc/>
    public bool IsTrusted(in NetAddress server, ReadOnlySpan<byte> serverKey64)
    {
        if (serverKey64.Length != 64 || !(server == _server)) return false;
        Span<byte> digest = stackalloc byte[32];
        _crypto.Sha256(serverKey64, digest);
        return CryptographicOperations.FixedTimeEquals(digest, _fingerprint);
    }
}
