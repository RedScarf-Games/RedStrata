using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using RedStrata.Core.IO;

namespace RedStrata.Assets;

/// <summary>An <see cref="IAssetSource"/> backed by one opened .rspak file.</summary>
public sealed class PakAssetSource : IAssetSource
{
    private readonly RsPakFile _pak;
    private readonly AssetInfo[] _infos;
    private readonly bool[] _compressed;

    /// <summary>Wraps an already opened pack. The source takes ownership of <paramref name="pak"/>.</summary>
    public PakAssetSource(RsPakFile pak, string name, int priority)
    {
        _pak = pak ?? throw new ArgumentNullException(nameof(pak));
        Name = name;
        Priority = priority;
        _infos = new AssetInfo[pak.Count];
        _compressed = new bool[pak.Count];
        for (int i = 0; i < _infos.Length; i++)
        {
            PakEntryInfo e = pak.GetInfo(i);
            _compressed[i] = e.Compression != PakCompression.None;
            _infos[i] = new AssetInfo(e.Id, e.Path, e.FourCC, e.ContentHash, pak.Dependencies(i).ToArray(),
                this, i, e.RawSize);
        }
    }

    /// <summary>Opens a pack file from disk.</summary>
    public static PakAssetSource Open(IFileSystem fs, string path, int priority)
    {
        RsPakFile pak = RsPakFile.Open(fs, path);
        try
        {
            return new PakAssetSource(pak, path, priority);
        }
        catch
        {
            pak.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public int Priority { get; }

    /// <summary>Packs never change at runtime; hot reload comes from loose sources.</summary>
    public event Action<AssetId>? Changed { add { } remove { } }

    /// <inheritdoc/>
    public bool TryFind(AssetId id, [NotNullWhen(true)] out AssetInfo? info)
    {
        if (_pak.TryFind(id, out int index))
        {
            info = _infos[index];
            return true;
        }
        info = null;
        return false;
    }

    /// <inheritdoc/>
    public ReadOnlySpan<byte> Read(AssetInfo info, out byte[]? owned)
    {
        if (info.EntryIndex < 0 || info.EntryIndex >= _infos.Length || _infos[info.EntryIndex] != info)
            throw new ArgumentException("Asset does not belong to this pack.", nameof(info));

        int i = info.EntryIndex;
        if (_compressed[i])
        {
            owned = _pak.ReadDecompressed(i);
            return owned;
        }
        owned = null;
        return _pak.GetStoredSpan(i);
    }

    /// <inheritdoc/>
    public void Dispose() => _pak.Dispose();
}
