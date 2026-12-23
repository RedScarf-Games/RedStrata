using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RedStrata.Assets;
using RedStrata.Core.Jobs;

namespace RedStrata.Assets.Tests;

/// <summary>In-memory asset source with a test-controlled Changed event.</summary>
internal sealed class MemSource : IAssetSource
{
    private readonly Dictionary<AssetId, (AssetInfo Info, byte[] Data)> _items = new();
    private readonly List<AssetInfo> _order = new();

    public MemSource(string name, int priority)
    {
        Name = name;
        Priority = priority;
    }

    public string Name { get; }

    public int Priority { get; }

    public int DisposeCount { get; private set; }

    public event Action<AssetId>? Changed;

    /// <summary>Adds or replaces an asset.</summary>
    public AssetInfo Add(string path, uint fourCC, byte[] data, params AssetId[] deps)
    {
        var id = AssetId.FromPath(path);
        var info = new AssetInfo(id, AssetId.NormalizePath(path), fourCC, 0, deps, this, _order.Count, data.Length);
        _order.Add(info);
        _items[id] = (info, data);
        return info;
    }

    /// <summary>Replaces the bytes of an existing asset and raises Changed.</summary>
    public void Modify(string path, byte[] data)
    {
        var id = AssetId.FromPath(path);
        var old = _items[id].Info;
        var info = new AssetInfo(id, old.Path, old.FourCC, old.ContentHash + 1, old.Dependencies, this, old.EntryIndex, data.Length);
        _order[old.EntryIndex] = info;
        _items[id] = (info, data);
        Changed?.Invoke(id);
    }

    /// <summary>Raises Changed without changing data.</summary>
    public void Raise(AssetId id) => Changed?.Invoke(id);

    public bool TryFind(AssetId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AssetInfo? info)
    {
        if (_items.TryGetValue(id, out var item))
        {
            info = item.Info;
            return true;
        }
        info = null;
        return false;
    }

    public ReadOnlySpan<byte> Read(AssetInfo info, out byte[]? owned)
    {
        owned = (byte[])_items[info.Id].Data.Clone();
        return owned;
    }

    public void Dispose() => DisposeCount++;
}

/// <summary>Raw loader that counts parses and records load order.</summary>
internal sealed class CountingRawLoader : IAssetLoader<CountedBlob>
{
    private readonly List<string> _log;
    private readonly object _gate = new();

    public CountingRawLoader(List<string> log) => _log = log;

    public int ParseCount { get; private set; }

    public uint FourCC => AssetTypes.Raw;

    public CountedBlob Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        lock (_gate)
        {
            ParseCount++;
            _log.Add(info.Path);
        }
        if (data.Length >= 3 && data[0] == 'b' && data[1] == 'a' && data[2] == 'd')
            throw new System.IO.InvalidDataException("rejected by test loader");
        return new CountedBlob(info.Path, data.ToArray());
    }
}

/// <summary>Parsed value used by runtime tests.</summary>
internal sealed class CountedBlob(string path, byte[] bytes)
{
    public string Path { get; } = path;

    public byte[] Bytes { get; } = bytes;
}

internal static class RuntimeTestUtil
{
    /// <summary>Pumps the main thread until the task completes or the timeout elapses.</summary>
    public static T Await<T>(AssetManager manager, Task<T> task, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Asset task did not complete.");
            manager.ProcessMainThread(TimeSpan.FromMilliseconds(5));
        }
        return task.Result;
    }

    public static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);
}
