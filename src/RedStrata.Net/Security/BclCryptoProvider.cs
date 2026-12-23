using System;
using System.Security.Cryptography;

namespace RedStrata.Net.Security;

/// <summary>Production provider built only on System.Security.Cryptography (BCL).</summary>
public sealed class BclCryptoProvider : ICryptoProvider
{
    /// <summary>Shared instance; the provider holds no state.</summary>
    public static readonly BclCryptoProvider Instance = new();

    /// <inheritdoc />
    public bool IsSecure => true;

    /// <inheritdoc />
    public IKeyAgreement CreateKeyAgreement() => new Ecdh();

    /// <inheritdoc />
    public ISigningKey CreateSigningKey() => new Ecdsa();

    /// <inheritdoc />
    public bool Verify(ReadOnlySpan<byte> publicKey64, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature64)
    {
        if (publicKey64.Length != 64 || signature64.Length != 64) return false;
        try
        {
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = publicKey64.Slice(0, 32).ToArray(), Y = publicKey64.Slice(32, 32).ToArray() },
            });
            return ecdsa.VerifyData(data, signature64, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Sha256(ReadOnlySpan<byte> data, Span<byte> digest32) => SHA256.HashData(data, digest32);

    /// <inheritdoc />
    public void HmacSha256(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> mac32) =>
        HMACSHA256.HashData(key, data, mac32);

    /// <inheritdoc />
    public void Hkdf(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, Span<byte> output) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, output, salt, info);

    /// <inheritdoc />
    public IAead CreateAead(ReadOnlySpan<byte> key16) => new Gcm(key16);

    private sealed class Ecdh : IKeyAgreement
    {
        private readonly ECDiffieHellman _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _pub = new byte[64];

        public Ecdh()
        {
            var p = _ecdh.ExportParameters(false);
            p.Q.X!.CopyTo(_pub, 0);
            p.Q.Y!.CopyTo(_pub, 32);
        }

        public ReadOnlySpan<byte> PublicKey => _pub;

        public bool Agree(ReadOnlySpan<byte> peerPublicKey, Span<byte> sharedSecret32)
        {
            if (peerPublicKey.Length != 64 || sharedSecret32.Length < 32) return false;
            try
            {
                using var peer = ECDiffieHellman.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = peerPublicKey.Slice(0, 32).ToArray(), Y = peerPublicKey.Slice(32, 32).ToArray() },
                });
                // Raw X coordinate hashed with SHA-256 (KDF step is done by HKDF later).
                byte[] secret = _ecdh.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256);
                secret.AsSpan().CopyTo(sharedSecret32);
                CryptographicOperations.ZeroMemory(secret);
                return true;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or PlatformNotSupportedException)
            {
                // Off-curve or malformed peer points are rejected here, not propagated.
                return false;
            }
        }

        public void Dispose() => _ecdh.Dispose();
    }

    private sealed class Ecdsa : ISigningKey
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly byte[] _pub = new byte[64];

        public Ecdsa()
        {
            var p = _key.ExportParameters(false);
            p.Q.X!.CopyTo(_pub, 0);
            p.Q.Y!.CopyTo(_pub, 32);
        }

        public ReadOnlySpan<byte> PublicKey => _pub;

        public int Sign(ReadOnlySpan<byte> data, Span<byte> signature64) =>
            _key.SignData(data, signature64, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        public void Dispose() => _key.Dispose();
    }

    private sealed class Gcm : IAead
    {
        private readonly AesGcm _aes;

        public Gcm(ReadOnlySpan<byte> key16) => _aes = new AesGcm(key16, 16);

        public void Seal(ReadOnlySpan<byte> nonce12, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag16) =>
            _aes.Encrypt(nonce12, plaintext, ciphertext, tag16, aad);

        public bool Open(ReadOnlySpan<byte> nonce12, ReadOnlySpan<byte> aad, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag16, Span<byte> plaintext)
        {
            try
            {
                _aes.Decrypt(nonce12, ciphertext, tag16, plaintext, aad);
                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }

        public void Dispose() => _aes.Dispose();
    }
}
