using System;
using System.Buffers.Binary;
using RedStrata.Core.Serialization;

namespace RedStrata.Storage;

/// <summary>
/// Framing shared by manifest, region and global files:
/// magic[4], version u16, reserved u16 (zero), payload length u32, payload, CRC32C u32 over all preceding bytes.
/// </summary>
internal static class Envelope
{
    public const int HeaderSize = 12;
    public const int OverheadSize = HeaderSize + 4;
    public const ushort Version = 1;
    public const int MaxPayloadBytes = 256 * 1024 * 1024;

    public static byte[] Wrap(ReadOnlySpan<byte> magic, ReadOnlySpan<byte> payload)
    {
        if (magic.Length != 4)
        {
            throw new ArgumentException("Envelope magic must be four bytes.", nameof(magic));
        }

        if (payload.Length > MaxPayloadBytes)
        {
            throw new ArgumentException("Envelope payload is too large.", nameof(payload));
        }

        int total = OverheadSize + payload.Length;
        byte[] file = new byte[total];
        magic.CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)payload.Length);
        payload.CopyTo(file.AsSpan(HeaderSize));
        uint crc = Crc32C.Compute(file.AsSpan(0, total - 4));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(total - 4), crc);
        return file;
    }

    /// <summary>
    /// True for an intact file of a later envelope version. Every version keeps the magic, the version and the trailing CRC,
    /// which tells a newer file from a damaged one.
    /// </summary>
    public static bool IsNewer(ReadOnlySpan<byte> magic, ReadOnlySpan<byte> file) =>
        file.Length >= OverheadSize && file.Slice(0, 4).SequenceEqual(magic)
        && BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(4)) > Version
        && Crc32C.Compute(file.Slice(0, file.Length - 4)) == BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(file.Length - 4));

    /// <summary>Validates the whole file and returns a copy of its payload.</summary>
    public static byte[] Unwrap(ReadOnlySpan<byte> magic, ReadOnlySpan<byte> file)
    {
        if (file.Length < OverheadSize)
        {
            throw new StorageCorruptException("Envelope is truncated.");
        }

        if (!file.Slice(0, 4).SequenceEqual(magic))
        {
            throw new StorageCorruptException("Envelope magic mismatch.");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(4)) != Version)
        {
            throw new StorageCorruptException("Unsupported envelope version.");
        }

        if (BinaryPrimitives.ReadUInt16LittleEndian(file.Slice(6)) != 0)
        {
            throw new StorageCorruptException("Envelope reserved field is not zero.");
        }

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(8));
        if (length != (long)(file.Length - OverheadSize))
        {
            throw new StorageCorruptException("Envelope length does not match file size.");
        }

        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(file.Length - 4));
        if (Crc32C.Compute(file.Slice(0, file.Length - 4)) != stored)
        {
            throw new StorageCorruptException("Envelope CRC32C mismatch.");
        }

        return file.Slice(HeaderSize, (int)length).ToArray();
    }
}
