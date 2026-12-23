using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Dev;

/// <summary>
/// Development asset source: cooks loose files from a source folder on demand, so edits show up
/// without running the packer. Mount it alongside (or instead of) a pack; higher priority wins.
/// All state is guarded by one lock. <see cref="Changed"/> is raised outside the lock.
/// </summary>
public sealed class DevAssetSource : IAssetSource
{
    private readonly string _root;
    private readonly AssetCooker _cooker;
    private readonly int _priority;
    private readonly string _name;
    private readonly object _gate = new();

    // id -> relative path of every cookable file under the root.
    private readonly Dictionary<AssetId, string> _index = new();
    // Slot per AssetInfo.EntryIndex; null until cooked or after invalidation.
    private readonly List<CookedAsset?> _slots = new();
    private readonly Dictionary<AssetId, int> _slotByAsset = new();
    private readonly List<AssetInfo?> _infos = new();

    private AssetWatcher? _watcher;
    private bool _disposed;

    /// <summary>Creates a dev source over <paramref name="sourceRoot"/>.</summary>
    public DevAssetSource(string sourceRoot, AssetCooker cooker, int priority, string name = "dev")
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        ArgumentNullException.ThrowIfNull(cooker);
        ArgumentNullException.ThrowIfNull(name);
        if (!Directory.Exists(sourceRoot))
        {
            throw new DirectoryNotFoundException($"Source folder not found: {sourceRoot}");
        }
        _root = Path.GetFullPath(sourceRoot);
        _cooker = cooker;
        _priority = priority;
        _name = name;
        RebuildIndex();
    }

    /// <inheritdoc />
    public string Name => _name;

    /// <inheritdoc />
    public int Priority => _priority;

    /// <inheritdoc />
    public event Action<AssetId>? Changed;

    /// <summary>Number of cookable source files currently indexed.</summary>
    public int IndexedCount
    {
        get
        {
            lock (_gate)
            {
                return _index.Count;
            }
        }
    }

    /// <summary>Subscribes to a watcher so file edits invalidate cached cooks.</summary>
    /// <param name="watcher">Watcher over the same source folder. Not owned by this source.</param>
    public void Attach(AssetWatcher watcher)
    {
        ArgumentNullException.ThrowIfNull(watcher);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_watcher is not null)
            {
                _watcher.Changed -= OnWatcherChanged;
            }
            _watcher = watcher;
            watcher.Changed += OnWatcherChanged;
        }
    }

    /// <summary>
    /// Drops cached cooks for <paramref name="ids"/> and every asset that depends on them, rescans the
    /// folder for added or removed files, and raises <see cref="Changed"/> for each dropped id.
    /// An empty list means "unknown set": everything is dropped.
    /// </summary>
    public void Invalidate(IReadOnlyList<AssetId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        List<AssetId> notify = new();
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            RebuildIndex();
            bool all = ids.Count == 0;
            HashSet<AssetId> changedSet = new();
            foreach (AssetId id in ids)
            {
                changedSet.Add(id);
            }

            for (int i = 0; i < _slots.Count; i++)
            {
                CookedAsset? cooked = _slots[i];
                if (cooked is null)
                {
                    continue;
                }
                if (all || changedSet.Contains(cooked.Id) || DependsOn(cooked, changedSet))
                {
                    _slots[i] = null;
                    notify.Add(cooked.Id);
                }
            }
            // Ids that were never cooked but now exist or vanished still need notifying.
            foreach (AssetId id in ids)
            {
                if (!notify.Contains(id))
                {
                    notify.Add(id);
                }
            }
            if (all)
            {
                foreach (AssetId id in _index.Keys)
                {
                    if (!notify.Contains(id))
                    {
                        notify.Add(id);
                    }
                }
            }
        }
        foreach (AssetId id in notify)
        {
            Changed?.Invoke(id);
        }
    }

    /// <inheritdoc />
    public bool TryFind(AssetId id, [NotNullWhen(true)] out AssetInfo? info)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            info = null;
            if (!_index.TryGetValue(id, out string? rel))
            {
                return false;
            }
            if (!_slotByAsset.TryGetValue(id, out int slot))
            {
                slot = _slots.Count;
                _slots.Add(null);
                _infos.Add(null);
                _slotByAsset[id] = slot;
            }
            if (_slots[slot] is null)
            {
                CookedAsset cooked = _cooker.CookFile(_root, rel);
                _slots[slot] = cooked;
                _infos[slot] = new AssetInfo(
                    id,
                    rel,
                    cooked.FourCC,
                    cooked.ContentHash,
                    cooked.DependencyIds,
                    this,
                    slot,
                    cooked.Data.Length);
            }
            info = _infos[slot];
            return info is not null;
        }
    }

    /// <inheritdoc />
    public ReadOnlySpan<byte> Read(AssetInfo info, out byte[]? owned)
    {
        ArgumentNullException.ThrowIfNull(info);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (info.EntryIndex < 0 || info.EntryIndex >= _slots.Count || _slots[info.EntryIndex] is not { } cooked)
            {
                throw new InvalidOperationException($"Asset {info.Id} was invalidated; call TryFind again.");
            }
            owned = cooked.Data;
            return cooked.Data;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_watcher is not null)
            {
                _watcher.Changed -= OnWatcherChanged;
                _watcher = null;
            }
            _index.Clear();
            _slots.Clear();
            _slotByAsset.Clear();
            _infos.Clear();
        }
    }

    private void OnWatcherChanged(IReadOnlyList<AssetId> ids)
    {
        Invalidate(ids);
    }

    private static bool DependsOn(CookedAsset cooked, HashSet<AssetId> changed)
    {
        // Includes not-found dependencies, so creating a missing file re-cooks its includers.
        foreach (DependencyRecord dep in cooked.Dependencies)
        {
            if (changed.Contains(AssetId.FromPath(dep.Path)))
            {
                return true;
            }
        }
        return false;
    }

    private void RebuildIndex()
    {
        // Caller holds _gate (or is the constructor).
        _index.Clear();
        foreach (string full in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(_root, full).Replace('\\', '/');
            if (IsIgnored(rel) || _cooker.Registry.Find(rel) is null)
            {
                continue;
            }
            AssetId id = AssetId.FromPath(rel);
            _index.TryAdd(id, rel);
        }
    }

    private static bool IsIgnored(string rel)
    {
        if (rel.EndsWith(".rspak", StringComparison.OrdinalIgnoreCase) ||
            rel.EndsWith(".rscache", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        foreach (string segment in rel.Split('/'))
        {
            if (string.Equals(segment, ".rscache", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
