using System.Collections.Generic;

namespace RedStrata.Entities;

/// <summary>
/// Fluent query description. Frozen and Disabled entities are excluded unless
/// <see cref="IncludeFrozen"/> or <see cref="IncludeDisabled"/> is called.
/// </summary>
public sealed class QueryBuilder
{
    private readonly EntityWorld _world;
    private readonly List<int> _with = new();
    private readonly List<int> _without = new();
    private readonly List<int> _write = new();
    private bool _hasChanged;
    private long _since;
    private bool _frozen;
    private bool _disabled;

    internal QueryBuilder(EntityWorld world) => _world = world;

    /// <summary>Requires component <typeparamref name="T"/>.</summary>
    public QueryBuilder With<T>() where T : unmanaged
    {
        _with.Add(_world.RegisterType<T>());
        return this;
    }

    /// <summary>Excludes entities that have component <typeparamref name="T"/>.</summary>
    public QueryBuilder Without<T>() where T : unmanaged
    {
        _without.Add(_world.RegisterType<T>());
        return this;
    }

    /// <summary>Requires component <typeparamref name="T"/> and marks it written when iterated.</summary>
    public QueryBuilder Write<T>() where T : unmanaged
    {
        int ti = _world.RegisterType<T>();
        _with.Add(ti);
        _write.Add(ti);
        return this;
    }

    /// <summary>Requires component <typeparamref name="T"/> for reading.</summary>
    public QueryBuilder Read<T>() where T : unmanaged
    {
        _with.Add(_world.RegisterType<T>());
        return this;
    }

    /// <summary>Only chunks where a required component was written after <paramref name="version"/>.</summary>
    public QueryBuilder ChangedSince(long version)
    {
        _hasChanged = true;
        _since = version;
        return this;
    }

    /// <summary>Includes entities with the Frozen tag.</summary>
    public QueryBuilder IncludeFrozen()
    {
        _frozen = true;
        return this;
    }

    /// <summary>Includes entities with the Disabled tag.</summary>
    public QueryBuilder IncludeDisabled()
    {
        _disabled = true;
        return this;
    }

    /// <summary>
    /// Builds the query view. The matcher for identical signatures is cached and shared, so repeated builds
    /// allocate nothing; the <see cref="ChangedSince"/> filter is carried by the returned view only.
    /// </summary>
    public QueryView Build()
    {
        int frozenTi = _frozen ? -1 : _world.RegisterType<Frozen>();
        int disabledTi = _disabled ? -1 : _world.RegisterType<Disabled>();
        Query q = _world.QueryCache.Get(_world, _with, _without, _write, frozenTi, disabledTi);
        return new QueryView(q, _hasChanged, _since);
    }
}
