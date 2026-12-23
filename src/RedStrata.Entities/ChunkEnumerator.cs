using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RedStrata.Entities;

/// <summary>One matched chunk: live entity handles and typed component spans.</summary>
public readonly struct ChunkView
{
    private readonly EntityWorld _world;
    private readonly Archetype _archetype;
    private readonly Chunk _chunk;

    internal ChunkView(EntityWorld world, Archetype archetype, Chunk chunk)
    {
        _world = world;
        _archetype = archetype;
        _chunk = chunk;
    }

    /// <summary>Live rows in this chunk.</summary>
    public int Count => _chunk.Count;

    /// <summary>Entity handles of the live rows.</summary>
    public ReadOnlySpan<Entity> Entities => new ReadOnlySpan<Entity>(_chunk.Entities, 0, _chunk.Count);

    /// <summary>Read-only span of component <typeparamref name="T"/>.</summary>
    public ReadOnlySpan<T> Read<T>() where T : unmanaged => SliceOf<T>(ColumnFor<T>());

    /// <summary>Mutable span of component <typeparamref name="T"/>. Stamps the chunk column with the world version.</summary>
    public Span<T> Write<T>() where T : unmanaged
    {
        int col = ColumnFor<T>();
        _chunk.Versions[col] = _world.Version;
        return SliceOf<T>(col);
    }

    private int ColumnFor<T>() where T : unmanaged
    {
        int col = _archetype.ColumnOf(TypeIndex<T>.Value);
        if (col < 0)
        {
            throw new InvalidOperationException("Chunk has no component " + typeof(T).Name + ".");
        }
        return col;
    }

    private Span<T> SliceOf<T>(int col) where T : unmanaged =>
        MemoryMarshal.Cast<byte, T>(new Span<byte>(_chunk.Columns[col], 0, _chunk.Count * Unsafe.SizeOf<T>()));
}

/// <summary>Allocation-free chunk iterator over a query's matches.</summary>
public struct ChunkEnumerator
{
    private readonly Query _query;
    private readonly bool _filter;
    private readonly long _since;
    private int _archetypeIndex;
    private int _chunkIndex;
    private ChunkView _current;

    internal ChunkEnumerator(Query query, bool filter, long since)
    {
        _query = query;
        _filter = filter;
        _since = since;
        _archetypeIndex = 0;
        _chunkIndex = 0;
        _current = default;
    }

    /// <summary>Current chunk.</summary>
    public readonly ChunkView Current => _current;

    /// <summary>Returns this enumerator for foreach.</summary>
    public readonly ChunkEnumerator GetEnumerator() => this;

    /// <summary>Advances to the next non-empty chunk that passes the change filter.</summary>
    public bool MoveNext()
    {
        while (_archetypeIndex < _query.Matched.Count)
        {
            Archetype a = _query.Matched[_archetypeIndex];
            if (_chunkIndex >= a.Chunks.Count)
            {
                _archetypeIndex++;
                _chunkIndex = 0;
                continue;
            }
            Chunk c = a.Chunks[_chunkIndex++];
            if (c.Count == 0 || (_filter && !_query.ChunkChanged(a, c, _since)))
            {
                continue;
            }
            _current = new ChunkView(_query.World, a, c);
            return true;
        }
        return false;
    }
}
