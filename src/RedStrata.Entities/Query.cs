using System.Collections.Generic;
using System.Threading;

namespace RedStrata.Entities;

/// <summary>
/// Shared compiled matcher for one signature (With, Without, Write, Frozen/Disabled exclusion).
/// Caches matching archetypes and refreshes them when new archetypes are created.
/// Holds no per-caller state: change filters live in <see cref="QueryView"/>.
/// </summary>
internal sealed class Query
{
    private readonly EntityWorld _world;
    private readonly int[] _with;
    private readonly int[] _without;
    private readonly int[] _write;
    private readonly List<Archetype> _matched = new();
    private int _seen;

    internal Query(EntityWorld world, int[] with, int[] without, int[] write)
    {
        _world = world;
        _with = with;
        _without = without;
        _write = write;
    }

    internal EntityWorld World => _world;

    internal int[] WithTypes => _with;

    internal int[] WithoutTypes => _without;

    internal int[] WriteTypes => _write;

    internal List<Archetype> Matched => _matched;

    /// <summary>
    /// Matches archetypes created since the last call. Thread-safe against other readers, because parallel systems
    /// can share one cached query. Archetypes themselves are only created between batches.
    /// </summary>
    internal void Refresh()
    {
        List<Archetype> all = _world.Archetypes;
        if (Volatile.Read(ref _seen) >= all.Count)
        {
            return;
        }
        lock (_matched)
        {
            int seen = _seen;
            while (seen < all.Count)
            {
                Archetype a = all[seen++];
                if (Matches(a))
                {
                    _matched.Add(a);
                }
            }
            Volatile.Write(ref _seen, seen);
        }
    }

    /// <summary>True when any required component column of the chunk was written after <paramref name="since"/>.</summary>
    internal bool ChunkChanged(Archetype a, Chunk c, long since)
    {
        for (int i = 0; i < _with.Length; i++)
        {
            int col = a.ColumnOf(_with[i]);
            if (col >= 0 && c.Versions[col] > since)
            {
                return true;
            }
        }
        return false;
    }

    private bool Matches(Archetype a)
    {
        for (int i = 0; i < _with.Length; i++)
        {
            if (!a.Has(_with[i]))
            {
                return false;
            }
        }
        for (int i = 0; i < _without.Length; i++)
        {
            if (a.Has(_without[i]))
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// Per-call view returned by <c>QueryBuilder.Build()</c>: a shared cached matcher plus this caller's
/// optional change filter. Two views with the same signature but different <c>ChangedSince</c> values are independent.
/// </summary>
public readonly struct QueryView
{
    private readonly Query _query;
    private readonly bool _filter;
    private readonly long _since;

    internal QueryView(Query query, bool filter, long since)
    {
        _query = query;
        _filter = filter;
        _since = since;
    }

    /// <summary>Number of matching live entities (respecting this view's change filter).</summary>
    public int Count()
    {
        _query.Refresh();
        int n = 0;
        List<Archetype> matched = _query.Matched;
        for (int i = 0; i < matched.Count; i++)
        {
            Archetype a = matched[i];
            if (!_filter)
            {
                n += a.EntityCount;
                continue;
            }
            for (int k = 0; k < a.Chunks.Count; k++)
            {
                Chunk c = a.Chunks[k];
                if (c.Count > 0 && _query.ChunkChanged(a, c, _since))
                {
                    n += c.Count;
                }
            }
        }
        return n;
    }

    /// <summary>Chunk-level iteration. Use <c>Write</c> on each chunk to get tracked mutable spans.</summary>
    public ChunkEnumerator Chunks()
    {
        _query.Refresh();
        return new ChunkEnumerator(_query, _filter, _since);
    }

    /// <summary>Per-entity iteration over one component. Access is treated as a write.</summary>
    public Each1<T1> Each<T1>() where T1 : unmanaged => new Each1<T1>(Chunks());

    /// <summary>Per-entity iteration over two components. Access is treated as a write.</summary>
    public Each2<T1, T2> Each<T1, T2>() where T1 : unmanaged where T2 : unmanaged => new Each2<T1, T2>(Chunks());

    /// <summary>Per-entity iteration over three components. Access is treated as a write.</summary>
    public Each3<T1, T2, T3> Each<T1, T2, T3>() where T1 : unmanaged where T2 : unmanaged where T3 : unmanaged =>
        new Each3<T1, T2, T3>(Chunks());
}
