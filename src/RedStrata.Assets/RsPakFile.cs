using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets;

/// <summary>Read-only metadata of one pack entry.</summary>
public readonly record struct PakEntryInfo(int Index, AssetId Id, string Path, uint FourCC, PakCompression Compression,
    long DataOffset, int StoredSize, int RawSize, ulong ContentHash, int DependencyCount);

/// <summary>
/// An opened .rspak file. Construction validates the whole table of contents (magic, version, checksums, bounds,
/// sorted ids, non-overlapping blobs) and rejects anything malformed with <see cref="WireFormatException"/>.
/// Spans returned by <see cref="GetStoredSpan"/> point into the mapping and are valid until <see cref="Dispose"/>.
/// </summary>
public sealed class RsPakFile : IDisposable
{
    private readonly IReadOnlyFileView _view;
    private readonly Entry[] _entries;
    private readonly AssetId[] _deps;

    private readonly record struct Entry(AssetId Id, string Path, uint FourCC, PakCompression Compression, long Offset,
        int Stored, int Raw, ulong Hash, int DepStart, int DepCount);

    private RsPakFile(IReadOnlyFileView view, string label)
    {
        _view = view;
        Label = label;
        try
        {
            (_entries, _deps) = Load(view, label);
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }

    public string Label { get; }

    public int Count => _entries.Length;

    /// <summary>Maps and validates a pack file.</summary>
    public static RsPakFile Open(IFileSystem fs, string path) => new(fs.Map(path), path);

    /// <summary>Validates a pack held in memory.</summary>
    public static RsPakFile FromBytes(byte[] bytes, string label = "memory") => new(new ArrayFileView(bytes), label);

    /// <summary>Validates a pack from an arbitrary view. The pack takes ownership of the view.</summary>
    public static RsPakFile FromView(IReadOnlyFileView view, string label) => new(view, label);

    public bool TryFind(AssetId id, out int index)
    {
        int lo = 0, hi = _entries.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            ulong v = _entries[mid].Id.Value;
            if (v == id.Value)
            {
                index = mid;
                return true;
            }
            if (v < id.Value) lo = mid + 1;
            else hi = mid - 1;
        }
        index = -1;
        return false;
    }

    public PakEntryInfo GetInfo(int index)
    {
        Entry e = _entries[index];
        return new PakEntryInfo(index, e.Id, e.Path, e.FourCC, e.Compression, e.Offset, e.Stored, e.Raw, e.Hash, e.DepCount);
    }

    public ReadOnlySpan<AssetId> Dependencies(int index)
    {
        Entry e = _entries[index];
        return _deps.AsSpan(e.DepStart, e.DepCount);
    }

    /// <summary>Zero-copy view of an uncompressed blob. Throws for compressed entries.</summary>
    public ReadOnlySpan<byte> GetStoredSpan(int index)
    {
        Entry e = _entries[index];
        if (e.Compression != PakCompression.None)
            throw new InvalidOperationException($"Entry '{e.Path}' is compressed; use {nameof(ReadDecompressed)}.");
        return _view.Span(e.Offset, e.Stored);
    }

    /// <summary>Returns the raw bytes of an entry, decompressing when needed, and verifies the content hash.</summary>
    public byte[] ReadDecompressed(int index)
    {
        Entry e = _entries[index];
        byte[] result = e.Compression == PakCompression.None ? _view.Span(e.Offset, e.Stored).ToArray() : Inflate(e);
        if (XxHash64.Compute(result) != e.Hash)
            throw new WireFormatException($"Invalid pack '{Label}': content hash mismatch for '{e.Path}'.");
        return result;
    }

    public void Dispose() => _view.Dispose();

    private byte[] Inflate(in Entry e)
    {
        byte[] result = new byte[e.Raw];
        ReadOnlySpan<byte> stored = _view.Span(e.Offset, e.Stored);
        try
        {
            using var input = new MemoryStream(stored.ToArray(), writable: false);
            using Stream s = e.Compression == PakCompression.Deflate
                ? new DeflateStream(input, CompressionMode.Decompress)
                : new BrotliStream(input, CompressionMode.Decompress);
            s.ReadExactly(result);
            if (s.ReadByte() != -1) throw new WireFormatException($"Invalid pack '{Label}': '{e.Path}' inflates to more than its raw size.");
        }
        catch (InvalidDataException ex)
        {
            throw new WireFormatException($"Invalid pack '{Label}': cannot decompress '{e.Path}': {ex.Message}");
        }
        return result;
    }

    private static (Entry[], AssetId[]) Load(IReadOnlyFileView view, string label)
    {
        if (view.Length < RsPakFormat.HeaderSize) throw Malformed(label, "file is smaller than the header");
        if (view.Length > int.MaxValue) throw Malformed(label, "file is larger than 2 GiB");
        int length = (int)view.Length;
        ReadOnlySpan<byte> all = view.Span(0, length);
        ReadOnlySpan<byte> h = all[..RsPakFormat.HeaderSize];

        if (BinaryPrimitives.ReadUInt32LittleEndian(h) != RsPakFormat.Magic) throw Malformed(label, "bad magic");
        if (BinaryPrimitives.ReadUInt16LittleEndian(h[4..]) != RsPakFormat.Version) throw Malformed(label, "unsupported version");
        if (BinaryPrimitives.ReadUInt16LittleEndian(h[6..]) != 0) throw Malformed(label, "unknown flags");
        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(h[8..]);
        uint depCount = BinaryPrimitives.ReadUInt32LittleEndian(h[12..]);
        ulong tocOffset = BinaryPrimitives.ReadUInt64LittleEndian(h[16..]);
        ulong depOffset = BinaryPrimitives.ReadUInt64LittleEndian(h[24..]);
        ulong nameOffset = BinaryPrimitives.ReadUInt64LittleEndian(h[32..]);
        ulong nameLength = BinaryPrimitives.ReadUInt64LittleEndian(h[40..]);
        uint tocCrc = BinaryPrimitives.ReadUInt32LittleEndian(h[48..]);
        uint headerCrc = BinaryPrimitives.ReadUInt32LittleEndian(h[52..]);
        if (BinaryPrimitives.ReadUInt64LittleEndian(h[56..]) != 0) throw Malformed(label, "reserved header bytes are not zero");
        if (Crc32C.Compute(h[..52]) != headerCrc) throw Malformed(label, "header checksum mismatch");

        if (entryCount > RsPakFormat.MaxEntries) throw Malformed(label, "entry count exceeds limit");
        if (depCount > RsPakFormat.MaxDependencies) throw Malformed(label, "dependency count exceeds limit");
        if (tocOffset != RsPakFormat.HeaderSize) throw Malformed(label, "unexpected table of contents offset");
        if (depOffset != RsPakFormat.HeaderSize + (ulong)entryCount * RsPakFormat.EntrySize) throw Malformed(label, "dependency table offset mismatch");
        if (nameOffset != depOffset + (ulong)depCount * RsPakFormat.DependencyEntrySize) throw Malformed(label, "name table offset mismatch");
        if (nameLength > RsPakFormat.MaxNameBytes) throw Malformed(label, "name table exceeds limit");
        ulong nameEnd = nameOffset + nameLength;
        if (nameEnd > (ulong)length) throw Malformed(label, "name table exceeds file");
        if (Crc32C.Compute(all[(int)tocOffset..(int)nameEnd]) != tocCrc) throw Malformed(label, "table of contents checksum mismatch");

        var deps = new AssetId[depCount];
        for (int i = 0; i < deps.Length; i++)
            deps[i] = new AssetId(BinaryPrimitives.ReadUInt64LittleEndian(all.Slice((int)depOffset + i * RsPakFormat.DependencyEntrySize)));

        var entries = new Entry[entryCount];
        var ranges = new (ulong Start, ulong End)[entryCount];
        ulong previousId = 0;
        for (int i = 0; i < entries.Length; i++)
        {
            ReadOnlySpan<byte> e = all.Slice(RsPakFormat.HeaderSize + i * RsPakFormat.EntrySize, RsPakFormat.EntrySize);
            ulong id = BinaryPrimitives.ReadUInt64LittleEndian(e);
            if (i > 0 && id <= previousId) throw Malformed(label, "entries are not sorted by id or contain duplicates");
            previousId = id;

            uint fourCC = BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            byte compressionByte = e[12];
            if (e[13] != 0 || e[14] != 0 || e[15] != 0) throw Malformed(label, "reserved entry bytes are not zero");
            if (compressionByte > (byte)PakCompression.Brotli) throw Malformed(label, "unknown compression");
            var compression = (PakCompression)compressionByte;

            ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(e[16..]);
            ulong stored = BinaryPrimitives.ReadUInt64LittleEndian(e[24..]);
            ulong raw = BinaryPrimitives.ReadUInt64LittleEndian(e[32..]);
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(e[40..]);
            uint depStart = BinaryPrimitives.ReadUInt32LittleEndian(e[48..]);
            uint entryDepCount = BinaryPrimitives.ReadUInt32LittleEndian(e[52..]);
            uint nameOff = BinaryPrimitives.ReadUInt32LittleEndian(e[56..]);
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(e[60..]);

            if (raw > RsPakFormat.MaxRawSize || stored > int.MaxValue) throw Malformed(label, "blob size exceeds limit");
            if (compression == PakCompression.None && stored != raw) throw Malformed(label, "uncompressed size mismatch");
            ulong alignment = compression == PakCompression.None ? (ulong)RsPakFormat.MappedAlignment : (ulong)RsPakFormat.PackedAlignment;
            if (offset % alignment != 0) throw Malformed(label, "blob is misaligned");
            if (offset < nameEnd || offset > (ulong)length || stored > (ulong)length - offset) throw Malformed(label, "blob lies outside the data region");
            if (depStart > depCount || entryDepCount > depCount - depStart) throw Malformed(label, "dependency range out of bounds");
            if (nameOff > nameLength || nameLen > nameLength - nameOff) throw Malformed(label, "name range out of bounds");

            ReadOnlySpan<byte> nameBytes = all.Slice((int)nameOffset + (int)nameOff, (int)nameLen);
            string path;
            try
            {
                path = new UTF8Encoding(false, true).GetString(nameBytes);
            }
            catch (DecoderFallbackException)
            {
                throw Malformed(label, "asset name is not valid UTF-8");
            }

            entries[i] = new Entry(new AssetId(id), path, fourCC, compression, (long)offset, (int)stored, (int)raw, hash, (int)depStart, (int)entryDepCount);
            ranges[i] = (offset, offset + stored);
        }

        Array.Sort(ranges, static (a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < ranges.Length; i++)
        {
            if (ranges[i].Start < ranges[i - 1].End) throw Malformed(label, "blobs overlap");
        }
        return (entries, deps);
    }

    private static WireFormatException Malformed(string label, string reason) => new($"Invalid pack '{label}': {reason}.");
}
