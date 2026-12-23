using System;
using System.Diagnostics.CodeAnalysis;

namespace RedStrata.Assets;

/// <summary>Resolved metadata of one asset, as reported by the source that owns it.</summary>
public sealed class AssetInfo
{
    public AssetInfo(AssetId id, string path, uint fourCC, ulong contentHash, AssetId[] dependencies, IAssetSource source, int entryIndex, int rawSize)
    {
        Id = id;
        Path = path;
        FourCC = fourCC;
        ContentHash = contentHash;
        Dependencies = dependencies;
        Source = source;
        EntryIndex = entryIndex;
        RawSize = rawSize;
    }

    public AssetId Id { get; }
    public string Path { get; }
    public uint FourCC { get; }
    public ulong ContentHash { get; }
    public AssetId[] Dependencies { get; }
    public IAssetSource Source { get; }

    /// <summary>Index of the entry inside a pack, or -1 for loose sources.</summary>
    public int EntryIndex { get; }
    public int RawSize { get; }
}

/// <summary>A place assets come from (a mounted pack, a patch, a DLC pack or the dev loose-file cooker).</summary>
public interface IAssetSource : IDisposable
{
    string Name { get; }

    /// <summary>Higher priority wins when several sources contain the same asset.</summary>
    int Priority { get; }

    /// <summary>Raised (possibly from any thread) when an asset's bytes changed.</summary>
    event Action<AssetId>? Changed;

    bool TryFind(AssetId id, [NotNullWhen(true)] out AssetInfo? info);

    /// <summary>
    /// Bytes of the asset. Uncompressed pack data is returned as a zero-copy span over the mapping; when
    /// <paramref name="owned"/> is non-null the span points into it instead.
    /// </summary>
    ReadOnlySpan<byte> Read(AssetInfo info, out byte[]? owned);
}

/// <summary>Thrown when no mounted source contains a requested asset.</summary>
public sealed class AssetNotFoundException(AssetId id) : Exception($"Asset {id} was not found in any mounted source.")
{
    public AssetId Id { get; } = id;
}
