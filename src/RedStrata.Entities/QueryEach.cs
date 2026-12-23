using System;

namespace RedStrata.Entities;

/// <summary>One entity row with a single writable component.</summary>
public readonly ref struct Row1<T1> where T1 : unmanaged
{
    private readonly ReadOnlySpan<Entity> _entities;
    private readonly Span<T1> _c1;
    private readonly int _index;

    internal Row1(ReadOnlySpan<Entity> entities, Span<T1> c1, int index)
    {
        _entities = entities;
        _c1 = c1;
        _index = index;
    }

    /// <summary>Entity handle of this row.</summary>
    public Entity Entity => _entities[_index];

    /// <summary>Writable component 1 of this row.</summary>
    public ref T1 C1 => ref _c1[_index];
}

/// <summary>One entity row with two writable components.</summary>
public readonly ref struct Row2<T1, T2> where T1 : unmanaged where T2 : unmanaged
{
    private readonly ReadOnlySpan<Entity> _entities;
    private readonly Span<T1> _c1;
    private readonly Span<T2> _c2;
    private readonly int _index;

    internal Row2(ReadOnlySpan<Entity> entities, Span<T1> c1, Span<T2> c2, int index)
    {
        _entities = entities;
        _c1 = c1;
        _c2 = c2;
        _index = index;
    }

    /// <summary>Entity handle of this row.</summary>
    public Entity Entity => _entities[_index];

    /// <summary>Writable component 1 of this row.</summary>
    public ref T1 C1 => ref _c1[_index];

    /// <summary>Writable component 2 of this row.</summary>
    public ref T2 C2 => ref _c2[_index];
}

/// <summary>One entity row with three writable components.</summary>
public readonly ref struct Row3<T1, T2, T3> where T1 : unmanaged where T2 : unmanaged where T3 : unmanaged
{
    private readonly ReadOnlySpan<Entity> _entities;
    private readonly Span<T1> _c1;
    private readonly Span<T2> _c2;
    private readonly Span<T3> _c3;
    private readonly int _index;

    internal Row3(ReadOnlySpan<Entity> entities, Span<T1> c1, Span<T2> c2, Span<T3> c3, int index)
    {
        _entities = entities;
        _c1 = c1;
        _c2 = c2;
        _c3 = c3;
        _index = index;
    }

    /// <summary>Entity handle of this row.</summary>
    public Entity Entity => _entities[_index];

    /// <summary>Writable component 1 of this row.</summary>
    public ref T1 C1 => ref _c1[_index];

    /// <summary>Writable component 2 of this row.</summary>
    public ref T2 C2 => ref _c2[_index];

    /// <summary>Writable component 3 of this row.</summary>
    public ref T3 C3 => ref _c3[_index];
}

/// <summary>Allocation-free per-entity enumerator over one component. Access is treated as a write.</summary>
public ref struct Each1<T1> where T1 : unmanaged
{
    private ChunkEnumerator _chunks;
    private ReadOnlySpan<Entity> _entities;
    private Span<T1> _c1;
    private int _index;
    private int _count;

    internal Each1(ChunkEnumerator chunks)
    {
        _chunks = chunks;
        _index = -1;
        _count = 0;
    }

    /// <summary>Returns this enumerator for foreach.</summary>
    public readonly Each1<T1> GetEnumerator() => this;

    /// <summary>Advances to the next row, moving across chunks as needed.</summary>
    public bool MoveNext()
    {
        _index++;
        while (_index >= _count)
        {
            if (!_chunks.MoveNext())
            {
                return false;
            }
            ChunkView v = _chunks.Current;
            _count = v.Count;
            _index = 0;
            _entities = v.Entities;
            _c1 = v.Write<T1>();
        }
        return true;
    }

    /// <summary>Current row.</summary>
    public readonly Row1<T1> Current => new Row1<T1>(_entities, _c1, _index);
}

/// <summary>Allocation-free per-entity enumerator over two components. Access is treated as a write.</summary>
public ref struct Each2<T1, T2> where T1 : unmanaged where T2 : unmanaged
{
    private ChunkEnumerator _chunks;
    private ReadOnlySpan<Entity> _entities;
    private Span<T1> _c1;
    private Span<T2> _c2;
    private int _index;
    private int _count;

    internal Each2(ChunkEnumerator chunks)
    {
        _chunks = chunks;
        _index = -1;
        _count = 0;
    }

    /// <summary>Returns this enumerator for foreach.</summary>
    public readonly Each2<T1, T2> GetEnumerator() => this;

    /// <summary>Advances to the next row, moving across chunks as needed.</summary>
    public bool MoveNext()
    {
        _index++;
        while (_index >= _count)
        {
            if (!_chunks.MoveNext())
            {
                return false;
            }
            ChunkView v = _chunks.Current;
            _count = v.Count;
            _index = 0;
            _entities = v.Entities;
            _c1 = v.Write<T1>();
            _c2 = v.Write<T2>();
        }
        return true;
    }

    /// <summary>Current row.</summary>
    public readonly Row2<T1, T2> Current => new Row2<T1, T2>(_entities, _c1, _c2, _index);
}

/// <summary>Allocation-free per-entity enumerator over three components. Access is treated as a write.</summary>
public ref struct Each3<T1, T2, T3> where T1 : unmanaged where T2 : unmanaged where T3 : unmanaged
{
    private ChunkEnumerator _chunks;
    private ReadOnlySpan<Entity> _entities;
    private Span<T1> _c1;
    private Span<T2> _c2;
    private Span<T3> _c3;
    private int _index;
    private int _count;

    internal Each3(ChunkEnumerator chunks)
    {
        _chunks = chunks;
        _index = -1;
        _count = 0;
    }

    /// <summary>Returns this enumerator for foreach.</summary>
    public readonly Each3<T1, T2, T3> GetEnumerator() => this;

    /// <summary>Advances to the next row, moving across chunks as needed.</summary>
    public bool MoveNext()
    {
        _index++;
        while (_index >= _count)
        {
            if (!_chunks.MoveNext())
            {
                return false;
            }
            ChunkView v = _chunks.Current;
            _count = v.Count;
            _index = 0;
            _entities = v.Entities;
            _c1 = v.Write<T1>();
            _c2 = v.Write<T2>();
            _c3 = v.Write<T3>();
        }
        return true;
    }

    /// <summary>Current row.</summary>
    public readonly Row3<T1, T2, T3> Current => new Row3<T1, T2, T3>(_entities, _c1, _c2, _c3, _index);
}
