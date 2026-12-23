using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets;

/// <summary>
/// Layout constants of the .rspak v1 container. All integers are little-endian.
/// Layout: header (64 B) | entry table (64 B each, sorted by asset id) | dependency ids (8 B each) |
/// name table (UTF-8, no separators) | data blobs. Uncompressed blobs start on 4 KiB boundaries so they can be
/// memory-mapped and read zero-copy; compressed blobs start on 16-byte boundaries.
/// Header: magic u32 @0, version u16 @4, flags u16 @6 (must be 0), entryCount u32 @8, depCount u32 @12,
/// tocOffset u64 @16 (=64), depOffset u64 @24, nameOffset u64 @32, nameLength u64 @40,
/// tocCrc u32 @48 (CRC-32C over [64, nameOffset+nameLength)), headerCrc u32 @52 (CRC-32C over [0, 52)), reserved @56..64.
/// Entry: id u64 @0, fourCC u32 @8, compression u8 @12, reserved[3] @13, dataOffset u64 @16, storedSize u64 @24,
/// rawSize u64 @32, contentHash u64 @40 (XxHash64 of raw bytes), depStart u32 @48, depCount u32 @52,
/// nameOffset u32 @56 (relative to name table), nameLength u32 @60.
/// </summary>
public static class RsPakFormat
{
    /// <summary>"RSPK" read as a little-endian u32.</summary>
    public const uint Magic = 0x4B505352;
    public const ushort Version = 1;
    public const int HeaderSize = 64;
    public const int EntrySize = 64;
    public const int DependencyEntrySize = 8;
    public const int MaxEntries = 1 << 20;
    public const int MaxDependencies = 1 << 22;
    public const int MaxNameBytes = 1 << 26;
    public const int MaxRawSize = 1 << 30;
    public const int MaxPathBytes = 1024;
    public const int MappedAlignment = 4096;
    public const int PackedAlignment = 16;
}

/// <summary>Blob compression used inside a pack.</summary>
public enum PakCompression : byte
{
    None = 0,
    Deflate = 1,
    Brotli = 2,
}

/// <summary>One asset to place in a pack. <see cref="Data"/> is the raw (uncompressed) payload.</summary>
public sealed record PakInput(string Path, uint FourCC, PakCompression Compression, byte[] Data, IReadOnlyList<AssetId>? Dependencies = null);

/// <summary>Builds deterministic .rspak files. Output depends only on the inputs (no timestamps, sorted ids).</summary>
public static class RsPakWriter
{
    private sealed record Item(AssetId Id, byte[] NameBytes, uint FourCC, PakCompression Compression, byte[] Stored, int RawSize, ulong Hash, AssetId[] Deps, string Name);

    public static byte[] Build(IReadOnlyList<PakInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count > RsPakFormat.MaxEntries) throw new ArgumentException("Too many assets for one pack.", nameof(inputs));

        var items = new Item[inputs.Count];
        for (int i = 0; i < items.Length; i++) items[i] = Prepare(inputs[i]);
        Array.Sort(items, static (a, b) => a.Id.CompareTo(b.Id));
        for (int i = 1; i < items.Length; i++)
        {
            if (items[i].Id == items[i - 1].Id)
                throw new ArgumentException($"Duplicate asset id for '{items[i].Name}'.", nameof(inputs));
        }

        long depTotal = 0, nameTotal = 0;
        foreach (Item it in items)
        {
            depTotal += it.Deps.Length;
            nameTotal += it.NameBytes.Length;
        }
        if (depTotal > RsPakFormat.MaxDependencies || nameTotal > RsPakFormat.MaxNameBytes)
            throw new ArgumentException("Pack dependency or name table exceeds its limit.", nameof(inputs));

        long depOffset = RsPakFormat.HeaderSize + (long)items.Length * RsPakFormat.EntrySize;
        long nameStart = depOffset + depTotal * RsPakFormat.DependencyEntrySize;
        long nameEnd = nameStart + nameTotal;

        var offsets = new long[items.Length];
        long cursor = nameEnd;
        for (int i = 0; i < items.Length; i++)
        {
            int alignment = items[i].Compression == PakCompression.None ? RsPakFormat.MappedAlignment : RsPakFormat.PackedAlignment;
            cursor = Align(cursor, alignment);
            offsets[i] = cursor;
            cursor += items[i].Stored.Length;
        }
        if (cursor > int.MaxValue) throw new ArgumentException("Pack exceeds 2 GiB.", nameof(inputs));

        var buffer = new byte[cursor];
        Span<byte> span = buffer;
        BinaryPrimitives.WriteUInt32LittleEndian(span[0..], RsPakFormat.Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], RsPakFormat.Version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)items.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)depTotal);
        BinaryPrimitives.WriteUInt64LittleEndian(span[16..], RsPakFormat.HeaderSize);
        BinaryPrimitives.WriteUInt64LittleEndian(span[24..], (ulong)depOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(span[32..], (ulong)nameStart);
        BinaryPrimitives.WriteUInt64LittleEndian(span[40..], (ulong)nameTotal);

        int depIndex = 0;
        long nameCursor = 0;
        for (int i = 0; i < items.Length; i++)
        {
            Item it = items[i];
            Span<byte> e = span.Slice(RsPakFormat.HeaderSize + i * RsPakFormat.EntrySize, RsPakFormat.EntrySize);
            BinaryPrimitives.WriteUInt64LittleEndian(e[0..], it.Id.Value);
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], it.FourCC);
            e[12] = (byte)it.Compression;
            BinaryPrimitives.WriteUInt64LittleEndian(e[16..], (ulong)offsets[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(e[24..], (ulong)it.Stored.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(e[32..], (ulong)it.RawSize);
            BinaryPrimitives.WriteUInt64LittleEndian(e[40..], it.Hash);
            BinaryPrimitives.WriteUInt32LittleEndian(e[48..], (uint)depIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(e[52..], (uint)it.Deps.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(e[56..], (uint)nameCursor);
            BinaryPrimitives.WriteUInt32LittleEndian(e[60..], (uint)it.NameBytes.Length);

            foreach (AssetId dep in it.Deps)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(span[(int)(depOffset + depIndex * RsPakFormat.DependencyEntrySize)..], dep.Value);
                depIndex++;
            }

            Array.Copy(it.NameBytes, 0, buffer, (int)(nameStart + nameCursor), it.NameBytes.Length);
            nameCursor += it.NameBytes.Length;
            Array.Copy(it.Stored, 0, buffer, offsets[i], it.Stored.Length);
        }

        uint tocCrc = Crc32C.Compute(buffer.AsSpan(RsPakFormat.HeaderSize, (int)(nameEnd - RsPakFormat.HeaderSize)));
        BinaryPrimitives.WriteUInt32LittleEndian(span[48..], tocCrc);
        BinaryPrimitives.WriteUInt32LittleEndian(span[52..], Crc32C.Compute(buffer.AsSpan(0, 52)));
        return buffer;
    }

    /// <summary>Builds the pack and atomically writes it through <paramref name="fs"/>.</summary>
    public static void Write(IFileSystem fs, string path, IReadOnlyList<PakInput> inputs) =>
        fs.WriteAllBytesAtomic(path, Build(inputs));

    private static Item Prepare(PakInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Data);
        string name = AssetId.NormalizePath(input.Path);
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        if (name.Length == 0 || nameBytes.Length > RsPakFormat.MaxPathBytes)
            throw new ArgumentException($"Invalid asset path '{input.Path}'.", nameof(input));
        if (input.Data.Length > RsPakFormat.MaxRawSize)
            throw new ArgumentException($"Asset '{name}' exceeds the maximum blob size.", nameof(input));

        PakCompression compression = input.Compression;
        byte[] stored = input.Data;
        if (compression != PakCompression.None)
        {
            byte[] packed = Compress(input.Data, compression);
            if (packed.Length < input.Data.Length) stored = packed;
            else compression = PakCompression.None;
        }

        var deps = new AssetId[input.Dependencies?.Count ?? 0];
        for (int i = 0; i < deps.Length; i++) deps[i] = input.Dependencies![i];

        return new Item(AssetId.FromPath(name), nameBytes, input.FourCC, compression, stored, input.Data.Length,
            XxHash64.Compute(input.Data), deps, name);
    }

    private static byte[] Compress(byte[] data, PakCompression compression)
    {
        using var ms = new MemoryStream();
        using (Stream s = compression == PakCompression.Deflate
                   ? new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true)
                   : new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            s.Write(data, 0, data.Length);
        }
        return ms.ToArray();
    }

    private static long Align(long value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
