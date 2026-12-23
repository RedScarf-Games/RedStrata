using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace RedStrata.Assets;

/// <summary>
/// Ordered set of mounted asset sources. Higher <see cref="IAssetSource.Priority"/> wins; ties go to the
/// source mounted first. Lookups read a copy-on-write snapshot and are safe from any thread.
/// </summary>
public sealed class AssetDatabase : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<IAssetSource, Action<AssetId>> _forwarders = new(ReferenceEqualityComparer.Instance);
    private volatile IAssetSource[] _sources = Array.Empty<IAssetSource>();

    /// <summary>Raised when any mounted source reports that an asset changed.</summary>
    public event Action<AssetId>? Changed;

    /// <summary>Snapshot of mounted sources in lookup order.</summary>
    public IReadOnlyList<IAssetSource> Sources => _sources;

    /// <summary>Mounts a source. Throws if the same instance is already mounted.</summary>
    public void Mount(IAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (Array.IndexOf(_sources, source) >= 0)
                throw new InvalidOperationException($"Source '{source.Name}' is already mounted.");

            Action<AssetId> forward = id => Changed?.Invoke(id);
            source.Changed += forward;
            _forwarders[source] = forward;

            var list = new List<IAssetSource>(_sources.Length + 1);
            bool inserted = false;
            foreach (IAssetSource s in _sources)
            {
                if (!inserted && source.Priority > s.Priority)
                {
                    list.Add(source);
                    inserted = true;
                }
                list.Add(s);
            }
            if (!inserted) list.Add(source);
            _sources = list.ToArray();
        }
    }

    /// <summary>Removes a source from lookup and stops forwarding its change events. Does not dispose it.</summary>
    public bool Unmount(IAssetSource source)
    {
        lock (_gate)
        {
            int index = Array.IndexOf(_sources, source);
            if (index < 0) return false;

            if (_forwarders.Remove(source, out Action<AssetId>? forward))
                source.Changed -= forward;

            var list = new List<IAssetSource>(_sources);
            list.RemoveAt(index);
            _sources = list.ToArray();
            return true;
        }
    }

    /// <summary>Finds the highest-priority source that contains <paramref name="id"/>.</summary>
    public bool TryFind(AssetId id, [NotNullWhen(true)] out AssetInfo? info)
    {
        foreach (IAssetSource source in _sources)
        {
            if (source.TryFind(id, out info)) return true;
        }
        info = null;
        return false;
    }

    /// <summary>Unsubscribes from all sources and disposes them.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            IAssetSource[] sources = _sources;
            _sources = Array.Empty<IAssetSource>();
            foreach (IAssetSource source in sources)
            {
                if (_forwarders.Remove(source, out Action<AssetId>? forward))
                    source.Changed -= forward;
                source.Dispose();
            }
        }
    }
}
