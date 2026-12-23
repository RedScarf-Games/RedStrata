using System;
using System.Security.Cryptography;
using RedStrata.Net;

namespace RedStrata.Net.Security;

/// <summary>
/// Long-term server identity: an ECDSA P-256 key pair built on the BCL. Export format is
/// D(32) || Qx(32) || Qy(32), 96 bytes; the public point is stored so import does not need a derivation.
/// Treat exported bytes as secret key material; never log them.
/// </summary>
public sealed class EcdsaIdentityKey : ISigningKey
{
    /// <summary>Exported length in bytes (private scalar plus public point).</summary>
    public const int ExportSize = 96;

    private readonly ECDsa _ecdsa;
    private readonly byte[] _publicKey = new byte[64];
    private bool _disposed;

    private EcdsaIdentityKey(ECDsa ecdsa, ECParameters parameters)
    {
        _ecdsa = ecdsa;
        parameters.Q.X!.CopyTo(_publicKey, 0);
        parameters.Q.Y!.CopyTo(_publicKey, 32);
    }

    /// <summary>Generates a fresh identity key.</summary>
    public static EcdsaIdentityKey Generate()
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new EcdsaIdentityKey(ecdsa, ecdsa.ExportParameters(false));
    }

    /// <summary>Restores an identity key from <see cref="Export"/> output.</summary>
    public static EcdsaIdentityKey Import(ReadOnlySpan<byte> exported)
    {
        if (exported.Length != ExportSize) throw new ArgumentException("Identity key must be 96 bytes.", nameof(exported));
        var parameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = exported.Slice(0, 32).ToArray(),
            Q = new ECPoint
            {
                X = exported.Slice(32, 32).ToArray(),
                Y = exported.Slice(64, 32).ToArray(),
            },
        };
        var ecdsa = ECDsa.Create(parameters);
        return new EcdsaIdentityKey(ecdsa, parameters);
    }

    /// <summary>Writes the 96-byte export into <paramref name="destination"/>.</summary>
    public void Export(Span<byte> destination)
    {
        if (destination.Length < ExportSize) throw new ArgumentException("Destination too small.", nameof(destination));
        ECParameters p = _ecdsa.ExportParameters(true);
        try
        {
            p.D!.CopyTo(destination.Slice(0, 32));
            p.Q.X!.CopyTo(destination.Slice(32, 32));
            p.Q.Y!.CopyTo(destination.Slice(64, 32));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(p.D);
        }
    }

    /// <inheritdoc/>
    public ReadOnlySpan<byte> PublicKey => _publicKey;

    /// <inheritdoc/>
    public int Sign(ReadOnlySpan<byte> data, Span<byte> signature64)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(EcdsaIdentityKey));
        if (signature64.Length < 64) throw new ArgumentException("Signature buffer must be 64 bytes.", nameof(signature64));
        if (!_ecdsa.TrySignData(data, signature64, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation, out int written))
        {
            throw new CryptographicException("ECDSA signing failed.");
        }
        return written;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ecdsa.Dispose();
    }
}
