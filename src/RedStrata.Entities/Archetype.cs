using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RedStrata.Entities;

/// <summary>Set of entities that share one exact component set, stored in chunks.</summary>
public sealed class Archetype
{
    /// <summary>Index in creation order. Creation order is deterministic for a given operation sequence.</summary>
    public readonly int Index;

    /// <summary>Sorted, unique component type indices.</summary>
    public readonly int[] Types;

    /// <summary>Byte size per column, parallel to <see cref="Types"/>.</summary>
    public readonly int[] Sizes;

    /// <summary>Rows per chunk.</summary>
    public readonly int Capacity;

    internal readonly List<Chunk> Chunks = new();

    /// <summary>The chunk that was emptied last, kept so that a count that moves around a chunk border does not allocate.</summary>
    private Chunk? _spare;

    private readonly int[] _columnByType;
    internal readonly Dictionary<int, int> AddEdges = new();
    internal readonly Dictionary<int, int> RemoveEdges = new();

    internal Archetype(int index, int[] types, int[] sizes)
    {
        Index = index;
        Types = types;
        Sizes = sizes;
        int rowBytes = Unsafe.SizeOf<Entity>();
        for (int i = 0; i < sizes.Length; i++)
        {
            rowBytes += sizes[i];
        }
        Capacity = Math.Max(1, Chunk.TargetBytes / rowBytes);
        _columnByType = new int[TypeIndexAllocator.Count];
        Array.Fill(_columnByType, -1);
        for (int i = 0; i < types.Length; i++)
        {
            _columnByType[types[i]] = i;
        }
    }

    /// <summary>Column of a component type, or -1 when the archetype does not contain it.</summary>
    public int ColumnOf(int typeIndex) =>
        (uint)typeIndex < (uint)_columnByType.Length ? _columnByType[typeIndex] : -1;

    /// <summary>True when the archetype contains the component type.</summary>
    public bool Has(int typeIndex) => ColumnOf(typeIndex) >= 0;

    /// <summary>Number of live entities in this archetype.</summary>
    public int EntityCount
    {
        get
        {
            int n = 0;
            for (int i = 0; i < Chunks.Count; i++)
            {
                n += Chunks[i].Count;
            }
            return n;
        }
    }

    internal Chunk AddChunk()
    {
        Chunk c = _spare ?? new Chunk(Chunks.Count, Sizes, Capacity);
        _spare = null;
        Chunks.Add(c);
        return c;
    }

    /// <summary>
    /// Takes the empty last chunk out of the list. It becomes the only spare and replaces an older one: chunks come and go at the
    /// end, so its index is that of the next chunk to add.
    /// </summary>
    internal void RemoveLastChunk()
    {
        Chunk c = Chunks[^1];
        Chunks.RemoveAt(Chunks.Count - 1);
        Array.Clear(c.Versions);
        _spare = c;
    }
}

/// <summary>Equality over sorted component type sets, used to find archetypes by their set.</summary>
internal sealed class TypeSetComparer : IEqualityComparer<int[]>
{
    /// <summary>Shared instance.</summary>
    public static readonly TypeSetComparer Instance = new();

    public bool Equals(int[]? x, int[]? y)
    {
        if (x is null || y is null || x.Length != y.Length)
        {
            return false;
        }
        for (int i = 0; i < x.Length; i++)
        {
            if (x[i] != y[i])
            {
                return false;
            }
        }
        return true;
    }

    public int GetHashCode(int[] obj)
    {
        HashCode h = new HashCode();
        for (int i = 0; i < obj.Length; i++)
        {
            h.Add(obj[i]);
        }
        return h.ToHashCode();
    }
}
