using System;

namespace RedStrata.Net.Security;

/// <summary>Ephemeral ECDH key agreement endpoint (P-256).</summary>
public interface IKeyAgreement : IDisposable
{
    /// <summary>Public key as 64 bytes: X || Y, big-endian, 32 bytes each.</summary>
    ReadOnlySpan<byte> PublicKey { get; }

    /// <summary>Derives a 32-byte shared secret from the peer public key. Returns false on invalid input.</summary>
    bool Agree(ReadOnlySpan<byte> peerPublicKey, Span<byte> sharedSecret32);
}

/// <summary>Signing identity (ECDSA P-256).</summary>
public interface ISigningKey : IDisposable
{
    /// <summary>Public key as 64 bytes: X || Y.</summary>
    ReadOnlySpan<byte> PublicKey { get; }

    /// <summary>Signs SHA-256(data). Writes a 64-byte IEEE P1363 signature. Returns bytes written.</summary>
    int Sign(ReadOnlySpan<byte> data, Span<byte> signature64);
}

/// <summary>
/// All cryptographic primitives used by the networking layer. Implementations must be
/// safe to call from the network thread. <see cref="BclCryptoProvider"/> is the default;
/// <see cref="InsecureCryptoProvider"/> exists only for loopback and tests.
/// </summary>
public interface ICryptoProvider
{
    /// <summary>False for providers that provide no security (tests and loopback only).</summary>
    bool IsSecure { get; }

    /// <summary>Creates an ephemeral ECDH P-256 key.</summary>
    IKeyAgreement CreateKeyAgreement();

    /// <summary>Creates a new ECDSA P-256 signing key.</summary>
    ISigningKey CreateSigningKey();

    /// <summary>Verifies a 64-byte P1363 ECDSA signature over SHA-256(data).</summary>
    bool Verify(ReadOnlySpan<byte> publicKey64, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature64);

    /// <summary>SHA-256 digest (32 bytes).</summary>
    void Sha256(ReadOnlySpan<byte> data, Span<byte> digest32);

    /// <summary>HMAC-SHA256 (32 bytes).</summary>
    void HmacSha256(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> mac32);

    /// <summary>HKDF-SHA256 extract-and-expand into <paramref name="output"/>.</summary>
    void Hkdf(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, Span<byte> output);

    /// <summary>Creates an AEAD (AES-128-GCM for secure providers) for the given 16-byte key.</summary>
    IAead CreateAead(ReadOnlySpan<byte> key16);
}

/// <summary>AEAD with 12-byte nonce and 16-byte tag.</summary>
public interface IAead : IDisposable
{
    /// <summary>Encrypts plaintext into ciphertext (same length) and writes the 16-byte tag.</summary>
    void Seal(ReadOnlySpan<byte> nonce12, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag16);

    /// <summary>Decrypts and authenticates. Returns false when the tag does not match.</summary>
    bool Open(ReadOnlySpan<byte> nonce12, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag16, Span<byte> plaintext);
}
