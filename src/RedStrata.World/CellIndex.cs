using System;
using RedStrata.Core.Mathematics;
using System.Collections.Generic;
using RedStrata.Core.Collections;

namespace RedStrata.World;

/// <summary>
/// Maps occupied cells to an entity id, bucketed per chunk. Answers occupancy and picking
/// for footprints without per-cell arrays. Entity id 0 is not allowed.
/// </summary>
public sealed class CellIndex
{
    private readonly LongMap<Dictionary<int, int>> _chunks = new();
    private int _count;

    public int Count => _count;

    /// <summary>Registers cell (x,y,z) as occupied by entity. Returns false if already occupied by another entity.</summary>
    public bool Add(int x, int y, int z, int entity)
    {
        if (entity == 0) throw new ArgumentOutOfRangeException(nameof(entity), "Entity id 0 is reserved.");
        var key = ChunkKey(x, z);
        int local = LocalKey(x, y, z);
        ref var map = ref _chunks.GetValueRefOrAddDefault(key, out bool existed);
        if (!existed) map = new Dictionary<int, int>();
        if (map.TryGetValue(local, out int current))
            return current == entity;
        map[local] = entity;
        _count++;
        return true;
    }

    /// <summary>Removes cell (x,y,z) if it belongs to entity.</summary>
    public bool Remove(int x, int y, int z, int entity)
    {
        if (!_chunks.TryGetValue(ChunkKey(x, z), out var map)) return false;
        int local = LocalKey(x, y, z);
        if (!map.TryGetValue(local, out int current) || current != entity) return false;
        map.Remove(local);
        _count--;
        if (map.Count == 0) _chunks.Remove(ChunkKey(x, z));
        return true;
    }

    /// <summary>Entity occupying the cell, or 0 when free.</summary>
    public int Get(int x, int y, int z)
    {
        if (!_chunks.TryGetValue(ChunkKey(x, z), out var map)) return 0;
        return map.TryGetValue(LocalKey(x, y, z), out int entity) ? entity : 0;
    }

    public bool IsOccupied(int x, int y, int z) => Get(x, y, z) != 0;

    /// <summary>Removes every cell owned by an entity by scanning the given cells.</summary>
    public int RemoveEntity(ReadOnlySpan<Int3> cells, int entity)
    {
        int removed = 0;
        foreach (var c in cells)
            if (Remove(c.X, c.Y, c.Z, entity)) removed++;
        return removed;
    }

    /// <summary>
    /// The live occupied cells of one chunk, or null when it has none. Keys are
    /// <c>y &lt;&lt; 8 | local z &lt;&lt; 4 | local x</c>, values are entity ids. Read only, and do not keep it.
    /// </summary>
    internal Dictionary<int, int>? ChunkEntries(int chunkX, int chunkZ) =>
        _chunks.TryGetValue(MathX.Pack(chunkX, chunkZ), out var map) ? map : null;

    /// <summary>Appends every occupied cell and its entity id (world coordinates) to <paramref name="into"/>.</summary>
    internal void CopyEntries(List<(Int3 Cell, int Entity)> into)
    {
        foreach (var kv in _chunks)
        {
            long key = kv.Key;
            int baseX = (int)(key >> 32) * WorldLayout.ChunkSize;
            int baseZ = (int)(uint)key * WorldLayout.ChunkSize;
            foreach (var e in kv.Value)
            {
                int local = e.Key;
                into.Add((new Int3(baseX + (local & 15), local >> 8, baseZ + ((local >> 4) & 15)), e.Value));
            }
        }
    }

    private static long ChunkKey(int x, int z) => MathX.Pack(WorldLayout.CellToChunkCoord(x), WorldLayout.CellToChunkCoord(z));

    // Local key: 4 bits x, 4 bits z in chunk, plus full y (y fits in 32-bit int).
    private static int LocalKey(int x, int y, int z) =>
        (y << 8) | (WorldLayout.CellToLocal(z) << 4) | WorldLayout.CellToLocal(x);
}
