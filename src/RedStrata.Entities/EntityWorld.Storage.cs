using System;
using System.Collections.Generic;
using System.Threading;

namespace RedStrata.Entities;

public sealed partial class EntityWorld
{
    // Guards growth and writes of _sizeByType and _keyByType: parallel systems register types while building queries.
    private readonly object _typeSync = new();

    /// <summary>Registers component <typeparamref name="T"/> in this world and returns its type index. Thread-safe.</summary>
    internal int RegisterType<T>() where T : unmanaged
    {
        int ti = TypeIndex<T>.Value;
        int[] sizes = Volatile.Read(ref _sizeByType);
        if (ti >= sizes.Length || Volatile.Read(ref sizes[ti]) == 0)
        {
            RegisterRaw(ti, TypeKey<T>.Value, Unsafe_SizeOf<T>());
        }
        return ti;
    }

    private void RegisterRaw(int ti, ulong key, int size)
    {
        if (size <= 0)
        {
            throw new ArgumentException("Component data must not be empty.");
        }
        lock (_typeSync)
        {
            EnsureTypeSlot(ti);
            if (_sizeByType[ti] == 0)
            {
                _keyByType[ti] = key;
                Volatile.Write(ref _sizeByType[ti], size);   // last: a non-zero size means "registered"
            }
            else if (_sizeByType[ti] != size)
            {
                throw new ArgumentException("Component size mismatch for type index " + ti + ".");
            }
        }
    }

    private void EnsureTypeSlot(int ti)
    {
        if (ti >= _sizeByType.Length)
        {
            int n = Math.Max(ti + 1, _sizeByType.Length * 2);
            Array.Resize(ref _keyByType, n);
            int[] sizes = new int[n];
            Array.Copy(_sizeByType, sizes, _sizeByType.Length);
            Volatile.Write(ref _sizeByType, sizes);
        }
    }

    private static int Unsafe_SizeOf<T>() where T : unmanaged => System.Runtime.CompilerServices.Unsafe.SizeOf<T>();

    private Archetype RequireAlive(Entity e)
    {
        if (!IsAlive(e))
        {
            throw new InvalidOperationException("Entity " + e + " is not alive in this world.");
        }
        return _archOf[e.Index]!;
    }

    private Archetype ArchetypeFor(int[] types)
    {
        if (_archetypeByTypes.TryGetValue(types, out Archetype? found))
        {
            return found;
        }
        int[] sizes = new int[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            sizes[i] = _sizeByType[types[i]];
        }
        Archetype a = new Archetype(_archetypes.Count, types, sizes);
        _archetypes.Add(a);
        _archetypeByTypes[types] = a;
        return a;
    }

    private Archetype AddTarget(Archetype src, int ti)
    {
        if (src.AddEdges.TryGetValue(ti, out int idx))
        {
            return _archetypes[idx];
        }
        Archetype dst = ArchetypeFor(WithType(src.Types, ti));
        src.AddEdges[ti] = dst.Index;
        return dst;
    }

    private Archetype RemoveTarget(Archetype src, int ti)
    {
        if (src.RemoveEdges.TryGetValue(ti, out int idx))
        {
            return _archetypes[idx];
        }
        Archetype dst = ArchetypeFor(WithoutType(src.Types, ti));
        src.RemoveEdges[ti] = dst.Index;
        return dst;
    }

    private static int[] WithType(int[] types, int ti)
    {
        int[] r = new int[types.Length + 1];
        int j = 0;
        bool placed = false;
        for (int i = 0; i < types.Length; i++)
        {
            if (!placed && ti < types[i])
            {
                r[j++] = ti;
                placed = true;
            }
            r[j++] = types[i];
        }
        if (!placed)
        {
            r[j] = ti;
        }
        return r;
    }

    private static int[] WithoutType(int[] types, int ti)
    {
        int[] r = new int[types.Length - 1];
        int j = 0;
        for (int i = 0; i < types.Length; i++)
        {
            if (types[i] != ti)
            {
                r[j++] = types[i];
            }
        }
        return r;
    }

    /// <summary>Reserves a row at the end of the archetype's dense row range.</summary>
    private static Chunk AllocRow(Archetype a, out int row)
    {
        int n = a.Chunks.Count;
        Chunk c = n > 0 ? a.Chunks[n - 1] : a.AddChunk();
        if (c.Count == c.Capacity)
        {
            c = a.AddChunk();
        }
        row = c.Count++;
        return c;
    }

    private void Bind(Entity e, Archetype a, Chunk c, int row)
    {
        _archOf[e.Index] = a;
        _chunkOf[e.Index] = c;
        _rowOf[e.Index] = row;
    }

    /// <summary>Swap-removes the entity's row, keeping each archetype's rows dense.</summary>
    private void RemoveRow(Entity e)
    {
        Archetype a = _archOf[e.Index]!;
        Chunk c = _chunkOf[e.Index]!;
        int row = _rowOf[e.Index];
        Chunk last = a.Chunks[a.Chunks.Count - 1];
        int lastRow = last.Count - 1;
        if (c != last || row != lastRow)
        {
            Entity moved = last.Entities[lastRow];
            c.Entities[row] = moved;
            for (int i = 0; i < a.Types.Length; i++)
            {
                int size = a.Sizes[i];
                Buffer.BlockCopy(last.Columns[i], lastRow * size, c.Columns[i], row * size, size);
                c.Versions[i] = _version;
            }
            _chunkOf[moved.Index] = c;
            _rowOf[moved.Index] = row;
        }
        last.Count--;
        if (last.Count == 0)
        {
            a.RemoveLastChunk();
        }
        _archOf[e.Index] = null;
        _chunkOf[e.Index] = null;
    }

    /// <summary>Moves an entity to another archetype, copying the columns both share.</summary>
    private void MoveEntity(Entity e, Archetype dst)
    {
        Archetype src = _archOf[e.Index]!;
        Chunk sc = _chunkOf[e.Index]!;
        int sr = _rowOf[e.Index];
        Chunk dc = AllocRow(dst, out int dr);
        for (int i = 0; i < src.Types.Length; i++)
        {
            int dcol = dst.ColumnOf(src.Types[i]);
            if (dcol < 0)
            {
                continue;
            }
            int size = src.Sizes[i];
            Buffer.BlockCopy(sc.Columns[i], sr * size, dc.Columns[dcol], dr * size, size);
        }
        for (int k = 0; k < dc.Versions.Length; k++)
        {
            dc.Versions[k] = _version;
        }
        RemoveRow(e);
        dc.Entities[dr] = e;
        Bind(e, dst, dc, dr);
    }
}
