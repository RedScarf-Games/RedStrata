using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;
using RedStrata.Net.Security;

namespace RedStrata.Server.Identity;

/// <summary>
/// Persistent server signing identity. The key file layout is:
/// magic "RSIK" (4) | version 1 (1) | ECDSA P-256 key export (96) | CRC-32C over the preceding 101 bytes, little endian (4).
/// </summary>
public static class ServerIdentity
{
    /// <summary>Key file magic bytes.</summary>
    public static ReadOnlySpan<byte> Magic => "RSIK"u8;

    /// <summary>Current key file format version.</summary>
    public const byte FormatVersion = 1;

    /// <summary>Total key file size in bytes.</summary>
    public const int FileSize = 4 + 1 + EcdsaIdentityKey.ExportSize + 4;

    private const int CrcOffset = FileSize - 4;

    /// <summary>
    /// Loads the identity at <paramref name="path"/>, or creates and atomically writes a new one when the file is absent.
    /// A present but invalid file throws <see cref="InvalidDataException"/> and is never overwritten.
    /// </summary>
    /// <param name="fs">File system used for all IO.</param>
    /// <param name="path">Key file path.</param>
    /// <param name="crypto">Crypto provider used for the SHA-256 fingerprint.</param>
    /// <returns>The signing key (owned by the caller, dispose when done) and the lowercase hex fingerprint.</returns>
    public static (ISigningKey Key, string FingerprintHex) LoadOrCreate(IFileSystem fs, string path, ICryptoProvider crypto)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(crypto);

        ISigningKey key = fs.FileExists(path) ? Read(fs, path) : Create(fs, path);
        return (key, Fingerprint(key.PublicKey, crypto));
    }

    /// <summary>Computes the lowercase hex SHA-256 fingerprint of a public key.</summary>
    public static string Fingerprint(ReadOnlySpan<byte> publicKey, ICryptoProvider crypto)
    {
        Span<byte> digest = stackalloc byte[32];
        crypto.Sha256(publicKey, digest);
        return Convert.ToHexStringLower(digest);
    }

    private static ISigningKey Create(IFileSystem fs, string path)
    {
        EcdsaIdentityKey key = EcdsaIdentityKey.Generate();
        Span<byte> secret = stackalloc byte[EcdsaIdentityKey.ExportSize];
        Span<byte> file = stackalloc byte[FileSize];
        try
        {
            key.Export(secret);
            Encode(secret, file);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !fs.DirectoryExists(dir))
            {
                fs.CreateDirectory(dir);
            }
            fs.WriteAllBytesAtomic(path, file);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(file);
        }
    }

    private static ISigningKey Read(IFileSystem fs, string path)
    {
        byte[] bytes = fs.ReadAllBytes(path);
        Span<byte> secret = stackalloc byte[EcdsaIdentityKey.ExportSize];
        try
        {
            if (bytes.Length != FileSize)
            {
                throw Corrupt(path, "expected " + FileSize + " bytes, found " + bytes.Length);
            }
            ReadOnlySpan<byte> span = bytes;
            if (!span[..4].SequenceEqual(Magic))
            {
                throw Corrupt(path, "bad magic");
            }
            if (span[4] != FormatVersion)
            {
                throw Corrupt(path, "unsupported version " + span[4]);
            }
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(span[CrcOffset..]);
            uint actual = Crc32C.Compute(span[..CrcOffset]);
            if (stored != actual)
            {
                throw Corrupt(path, "checksum mismatch");
            }
            span.Slice(5, EcdsaIdentityKey.ExportSize).CopyTo(secret);
            try
            {
                return EcdsaIdentityKey.Import(secret);
            }
            catch (Exception ex) when (ex is not InvalidDataException)
            {
                throw Corrupt(path, "key material rejected");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static void Encode(ReadOnlySpan<byte> secret, Span<byte> file)
    {
        Magic.CopyTo(file);
        file[4] = FormatVersion;
        secret.CopyTo(file[5..]);
        BinaryPrimitives.WriteUInt32LittleEndian(file[CrcOffset..], Crc32C.Compute(file[..CrcOffset]));
    }

    private static InvalidDataException Corrupt(string path, string reason) =>
        new("server identity file '" + path + "' is corrupt (" + reason + "). Move or delete it to generate a new identity; it was not modified.");
}
