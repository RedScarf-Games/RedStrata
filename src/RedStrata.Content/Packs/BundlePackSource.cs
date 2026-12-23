using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;

namespace RedStrata.Content.Packs;

/// <summary>
/// Pack stored as one bundle file. Layout: magic "RSPK", u16 version (1), varuint entry count, then per entry:
/// string path (varint length prefix, at most 256 bytes), varuint byte length, bytes. The whole bundle is
/// parsed and validated up front, so later reads cannot fail.
/// </summary>
public sealed class BundlePackSource : IPackSource
{
    /// <summary>Maximum entries in one bundle.</summary>
    public const int MaxEntries = 65536;

    /// <summary>Maximum size of one entry.</summary>
    public const int MaxEntryBytes = 4 << 20;

    /// <summary>Maximum total size of all entries.</summary>
    public const int MaxTotalBytes = 64 << 20;

    private const int MaxPathBytes = 256;
    private const ushort FormatVersion = 1;
    private static readonly byte[] Magic = { (byte)'R', (byte)'S', (byte)'P', (byte)'K' };

    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    /// <summary>Parses a bundle from a read-only view.</summary>
    /// <exception cref="WireFormatException">The bundle is corrupt or exceeds the limits.</exception>
    public BundlePackSource(IReadOnlyFileView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        long length = view.Length;
        if (length < 0 || length > MaxTotalBytes + 1024L * 1024)
            throw new WireFormatException("Bundle too large.");
        ReadOnlySpan<byte> data = view.Span(0, checked((int)length));
        var reader = new ByteReader(data);
        if (!reader.ReadBytes(Magic.Length).SequenceEqual(Magic)) throw new WireFormatException("Bad bundle magic.");
        if (reader.ReadU16() != FormatVersion) throw new WireFormatException("Unsupported bundle version.");
        int count = reader.ReadCount(MaxEntries);
        long total = 0;
        for (int i = 0; i < count; i++)
        {
            string path = reader.ReadString(MaxPathBytes);
            if (!IsSafePath(path)) throw new WireFormatException("Unsafe bundle path.");
            if (_files.ContainsKey(path)) throw new WireFormatException("Duplicate bundle path.");
            int size = reader.ReadCount(MaxEntryBytes);
            total += size;
            if (total > MaxTotalBytes) throw new WireFormatException("Bundle payload too large.");
            _files.Add(path, reader.ReadBytes(size).ToArray());
        }
        reader.ExpectEnd();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ListFiles()
    {
        var list = new List<string>(_files.Keys);
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    /// <inheritdoc />
    public bool Exists(string relativePath) => _files.ContainsKey(relativePath);

    /// <inheritdoc />
    public long Length(string relativePath) => _files.TryGetValue(relativePath, out byte[]? bytes) ? bytes.Length : -1;

    /// <inheritdoc />
    public byte[] ReadFile(string relativePath) =>
        _files.TryGetValue(relativePath, out byte[]? bytes) ? bytes : throw new KeyNotFoundException(relativePath);

    private static bool IsSafePath(string path)
    {
        if (path.Length == 0 || path[0] == '/' || path.Contains('\\', StringComparison.Ordinal)) return false;
        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..") return false;
        }
        return true;
    }
}
