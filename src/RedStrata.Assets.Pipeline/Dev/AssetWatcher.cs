using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RedStrata.Assets;

namespace RedStrata.Assets.Pipeline.Dev;

/// <summary>
/// Watches a source folder for changes and reports the affected asset ids after a short debounce.
/// Events arrive on a thread-pool thread. Changes to <c>.rscache</c> files are ignored.
/// </summary>
public sealed class AssetWatcher : IDisposable
{
    /// <summary>Quiet period after the last file-system event before <see cref="Changed"/> fires.</summary>
    public const int DebounceMilliseconds = 150;

    private readonly string _root;
    private readonly FileSystemWatcher _watcher;
    private readonly object _gate = new();
    private readonly HashSet<AssetId> _pending = new();
    private Timer? _timer;
    private bool _overflowed;
    private bool _disposed;

    /// <summary>
    /// Raised with the sorted, de-duplicated ids of changed assets. An empty list means the
    /// watcher lost track (buffer overflow) and every asset should be treated as changed.
    /// </summary>
    public event Action<IReadOnlyList<AssetId>>? Changed;

    /// <summary>Creates a watcher over <paramref name="sourceRoot"/> (recursive).</summary>
    /// <param name="sourceRoot">Source folder to watch. Must exist.</param>
    public AssetWatcher(string sourceRoot)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        _root = Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _watcher = new FileSystemWatcher(_root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = false,
        };
        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Deleted += OnFileEvent;
        _watcher.Renamed += OnRenamed;
        _watcher.Error += OnError;
    }

    /// <summary>Starts raising events.</summary>
    public void Start()
    {
        ThrowIfDisposed();
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Stops raising events. Pending debounced notifications are discarded.</summary>
    public void Stop()
    {
        _watcher.EnableRaisingEvents = false;
        lock (_gate)
        {
            _pending.Clear();
            _overflowed = false;
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Stop();
        _watcher.Changed -= OnFileEvent;
        _watcher.Created -= OnFileEvent;
        _watcher.Deleted -= OnFileEvent;
        _watcher.Renamed -= OnRenamed;
        _watcher.Error -= OnError;
        _watcher.Dispose();
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        Enqueue(e.FullPath);
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        Enqueue(e.OldFullPath);
        Enqueue(e.FullPath);
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        // Buffer overflow or similar: the exact set is unknown, so ask for a rescan of everything.
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _overflowed = true;
            ArmTimer();
        }
    }

    private void Enqueue(string fullPath)
    {
        if (!TryGetRelativePath(fullPath, out string rel))
        {
            return;
        }
        if (IsIgnored(rel))
        {
            return;
        }
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _pending.Add(AssetId.FromPath(rel));
            ArmTimer();
        }
    }

    private void ArmTimer()
    {
        // Caller holds _gate.
        if (_timer is null)
        {
            _timer = new Timer(OnTimer, null, DebounceMilliseconds, Timeout.Infinite);
        }
        else
        {
            _timer.Change(DebounceMilliseconds, Timeout.Infinite);
        }
    }

    private void OnTimer(object? state)
    {
        AssetId[] ids;
        lock (_gate)
        {
            if (_disposed || (_pending.Count == 0 && !_overflowed))
            {
                return;
            }
            ids = new AssetId[_pending.Count];
            _pending.CopyTo(ids);
            _pending.Clear();
            _overflowed = false;
        }
        Array.Sort(ids, static (a, b) => a.Value.CompareTo(b.Value));
        Changed?.Invoke(ids);
    }

    private bool TryGetRelativePath(string fullPath, out string rel)
    {
        rel = string.Empty;
        string full;
        try
        {
            full = Path.GetFullPath(fullPath);
        }
        catch (ArgumentException)
        {
            return false;
        }
        if (full.Length <= _root.Length + 1 ||
            !full.StartsWith(_root, StringComparison.OrdinalIgnoreCase) ||
            (full[_root.Length] != Path.DirectorySeparatorChar && full[_root.Length] != Path.AltDirectorySeparatorChar))
        {
            return false;
        }
        rel = full.Substring(_root.Length + 1).Replace('\\', '/');
        return true;
    }

    private static bool IsIgnored(string rel)
    {
        if (rel.EndsWith(".rscache", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        int start = 0;
        for (int i = 0; i <= rel.Length; i++)
        {
            if (i == rel.Length || rel[i] == '/')
            {
                if (string.Equals(rel.Substring(start, i - start), ".rscache", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                start = i + 1;
            }
        }
        return false;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
