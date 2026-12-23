using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>One cooked asset: uncompressed payload plus everything needed to pack and validate it.</summary>
public sealed class CookedAsset
{
    public CookedAsset(string path, uint fourCC, PakCompression compression, byte[] data,
        IReadOnlyList<DependencyRecord> dependencies, bool cacheHit)
    {
        Path = path;
        Id = AssetId.FromPath(path);
        FourCC = fourCC;
        Compression = compression;
        Data = data;
        Dependencies = dependencies;
        CacheHit = cacheHit;
        ContentHash = XxHash64.Compute(data);

        var ids = new List<AssetId>();
        foreach (DependencyRecord record in dependencies)
        {
            if (record.Found && record.Path != path)
            {
                ids.Add(AssetId.FromPath(record.Path));
            }
        }

        DependencyIds = ids.ToArray();
    }

    /// <summary>Source-relative logical path, forward slashes.</summary>
    public string Path { get; }

    public AssetId Id { get; }

    public uint FourCC { get; }

    public PakCompression Compression { get; }

    /// <summary>Uncompressed cooked bytes.</summary>
    public byte[] Data { get; }

    /// <summary>Every file read or probed while cooking.</summary>
    public IReadOnlyList<DependencyRecord> Dependencies { get; }

    /// <summary>Ids of the dependencies that exist.</summary>
    public AssetId[] DependencyIds { get; }

    public ulong ContentHash { get; }

    /// <summary>True when the output came from the incremental cache.</summary>
    public bool CacheHit { get; }
}
