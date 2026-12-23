using System;
using System.Buffers.Binary;
using RedStrata.Core.Determinism;

namespace RedStrata.Entities;

public sealed partial class EntityWorld
{
    /// <summary>
    /// Deterministic hash of all live entity state: handles (index and generation) and raw component bytes.
    /// Archetypes are visited in creation order, chunks in order, rows in slot order, and columns sorted by a stable
    /// per-type key, so the result does not depend on process-wide type indices or first-touch order.
    /// Reuses a per-world scratch buffer, so steady-state calls do not allocate.
    /// </summary>
    private int[] _orderScratch = new int[16];

    /// <param name="seed">Value folded into the hash first.</param>
    public ulong ComputeStateHash(ulong seed = 0)
    {
        ulong h = Hash64.Finalize(seed ^ 0x5EED_5747_E000_0001UL);
        for (int a = 0; a < _archetypes.Count; a++)
        {
            Archetype arch = _archetypes[a];
            int n = arch.Types.Length;
            if (_orderScratch.Length < n)
            {
                _orderScratch = new int[Math.Max(n, _orderScratch.Length * 2)];
            }
            Span<int> order = _orderScratch.AsSpan(0, n);
            for (int i = 0; i < n; i++)
            {
                order[i] = i;
            }
            // Insertion sort by stable type key; archetypes have few columns.
            for (int i = 1; i < n; i++)
            {
                int col = order[i];
                ulong key = _keyByType[arch.Types[col]];
                int j = i - 1;
                while (j >= 0 && _keyByType[arch.Types[order[j]]] > key)
                {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = col;
            }

            h = Hash64.Mix(h, n);
            for (int i = 0; i < n; i++)
            {
                h = Hash64.Mix(h, (long)_keyByType[arch.Types[order[i]]]);
            }

            for (int c = 0; c < arch.Chunks.Count; c++)
            {
                Chunk chunk = arch.Chunks[c];
                for (int row = 0; row < chunk.Count; row++)
                {
                    Entity e = chunk.Entities[row];
                    h = Hash64.Mix(h, ((long)e.Index << 32) | (uint)e.Generation);
                    for (int i = 0; i < n; i++)
                    {
                        int col = order[i];
                        int size = arch.Sizes[col];
                        ReadOnlySpan<byte> bytes = chunk.Columns[col].AsSpan(row * size, size);
                        h = FoldBytes(h, bytes);
                    }
                }
            }
        }
        return h;
    }

    private static ulong FoldBytes(ulong h, ReadOnlySpan<byte> bytes)
    {
        int i = 0;
        for (; i + 8 <= bytes.Length; i += 8)
        {
            h = Hash64.Mix(h, (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(i, 8)));
        }
        for (; i < bytes.Length; i++)
        {
            h = Hash64.Mix(h, bytes[i]);
        }
        return h;
    }
}
