using System;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets;

/// <summary>
/// Blocking access to a cooked pak, for loading screens and small games. Every call reads and parses the asset again;
/// use <see cref="AssetManager"/> for caching, async loading and hot reload.
/// </summary>
public sealed class AssetPack : IDisposable
{
    private readonly PakAssetSource _source;
    private bool _disposed;

    private AssetPack(PakAssetSource source) => _source = source;

    /// <summary>
    /// Opens a pak file. A damaged table of contents throws <see cref="WireFormatException"/>; a file that cannot be
    /// opened throws what the file system throws.
    /// </summary>
    public static AssetPack Open(string path, IFileSystem? files = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new AssetPack(PakAssetSource.Open(files ?? new PhysicalFileSystem(), path, 0));
    }

    public bool Contains(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _source.TryFind(AssetId.FromPath(path), out _);
    }

    /// <summary>Loads a cooked texture. Throws <see cref="WireFormatException"/> as <see cref="Load{T}"/> does.</summary>
    public TextureData LoadTexture(string path) => Load(path, new TextureLoader());

    /// <summary>Loads a cooked sound. Throws <see cref="WireFormatException"/> as <see cref="Load{T}"/> does.</summary>
    public PcmAudioData LoadSound(string path) => Load(path, new PcmAudioLoader());

    /// <summary>Loads a cooked model. Throws <see cref="WireFormatException"/> as <see cref="Load{T}"/> does.</summary>
    public MeshAsset LoadMesh(string path) => Load(path, new MeshLoader());

    /// <summary>
    /// Reads, verifies and parses an asset on the calling thread, then runs the finalizer of the loader. Throws
    /// <see cref="WireFormatException"/> naming the path when the asset is missing, of another type or damaged.
    /// </summary>
    public T Load<T>(string path, IAssetLoader<T> loader) where T : class
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(loader);
        if (!_source.TryFind(AssetId.FromPath(path), out AssetInfo? info))
            throw Fail(path, "is not in the pack");
        if (info.FourCC != loader.FourCC)
            throw Fail(path, $"has type '{AssetTypes.ToCode(info.FourCC)}', not '{AssetTypes.ToCode(loader.FourCC)}'");

        ReadOnlySpan<byte> data;
        byte[]? owned;
        try
        {
            data = _source.Read(info, out owned);
        }
        catch (Exception ex) when (ex is WireFormatException or InvalidDataException or InvalidOperationException or IOException)
        {
            // The decompressors report damaged data with several exception types.
            throw Fail(path, "is damaged: " + ex.Message);
        }

        // The source verifies the hash of what it decompresses, but not of bytes taken straight from the mapping.
        if (owned is null && XxHash64.Compute(data) != info.ContentHash)
            throw Fail(path, "is damaged: content hash mismatch");

        T asset;
        try
        {
            asset = loader.Parse(data, info);
        }
        catch (WireFormatException ex)
        {
            throw Fail(path, "is damaged: " + ex.Message);
        }
        loader.FinalizeOnMainThread(asset);
        return asset;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.Dispose();
    }

    private WireFormatException Fail(string path, string reason) => new($"Asset '{path}' of pack '{_source.Name}' {reason}.");
}
