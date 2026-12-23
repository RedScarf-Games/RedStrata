using System;
using System.Security.Cryptography;

namespace RedStrata.Net.Security;

/// <summary>
/// Provider with NO security: zero signatures, always-valid verification, no encryption
/// integrity. Only for loopback and automated tests. Constructing it requires an explicit
/// acknowledgement so it cannot be selected by accident.
/// </summary>
public sealed class InsecureCryptoProvider : ICryptoProvider
{
    /// <summary>Creates the provider. Pass <c>true</c> to acknowledge that it is insecure.</summary>
    public InsecureCryptoProvider(bool acknowledgeInsecure)
    {
        if (!acknowledgeInsecure)
            throw new InvalidOperationException("InsecureCryptoProvider requires explicit acknowledgement (loopback/tests only).");
    }

    /// <inheritdoc />
    public bool IsSecure => false;

    /// <inheritdoc />
    public IKeyAgreement CreateKeyAgreement() => new NullKey();

    /// <inheritdoc />
    public ISigningKey CreateSigningKey() => new NullKey();

    /// <inheritdoc />
    public bool Verify(ReadOnlySpan<byte> publicKey64, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature64) => true;

    /// <inheritdoc />
    public void Sha256(ReadOnlySpan<byte> data, Span<byte> digest32) => SHA256.HashData(data, digest32);

    /// <inheritdoc />
    public void HmacSha256(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> mac32) =>
        HMACSHA256.HashData(key, data, mac32);

    /// <inheritdoc />
    public void Hkdf(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, Span<byte> output) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, output, salt, info);

    /// <inheritdoc />
    public IAead CreateAead(ReadOnlySpan<byte> key16) => new NullAead();

    private sealed class NullKey : IKeyAgreement, ISigningKey
    {
        private readonly byte[] _pub = new byte[64];
        public ReadOnlySpan<byte> PublicKey => _pub;
        public bool Agree(ReadOnlySpan<byte> peerPublicKey, Span<byte> sharedSecret32)
        {
            sharedSecret32.Slice(0, 32).Clear();
            return true;
        }
        public int Sign(ReadOnlySpan<byte> data, Span<byte> signature64)
        {
            signature64.Slice(0, 64).Clear();
            return 64;
        }
        public void Dispose() { }
    }

    private sealed class NullAead : IAead
    {
        public void Seal(ReadOnlySpan<byte> nonce12, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag16)
        {
            plaintext.CopyTo(ciphertext);
            tag16.Slice(0, 16).Clear();
        }
        public bool Open(ReadOnlySpan<byte> nonce12, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag16, Span<byte> plaintext)
        {
            ciphertext.CopyTo(plaintext);
            return true;
        }
        public void Dispose() { }
    }
}
