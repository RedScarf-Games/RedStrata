using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.World;

/// <summary>
/// A 16x16x16 block section stored as a palette of BlockStateId plus packed palette indices. Bit width follows the
/// palette size: 0 (uniform), 1, 2, 4, 8 or 16. Index = y * 256 + z * 16 + x.
/// </summary>
public sealed class BlockSection
{
    public const int Edge = 16;
    public const int Volume = Edge * Edge * Edge;

    private readonly List<BlockStateId> _palette = new() { BlockStateId.None };
    private readonly Dictionary<ushort, int> _paletteIndex = new() { [0] = 0 };
    private PackedArray? _indices; // null while the section is uniform (palette size 1)

    public int PaletteCount => _palette.Count;

    /// <summary>Palette indices per cell, or null while no block was ever set. For bulk copies.</summary>
    internal PackedArray? Indices => _indices;

    /// <summary>The palette in index order; entry 0 is <see cref="BlockStateId.None"/>. For bulk copies.</summary>
    internal ReadOnlySpan<BlockStateId> Palette => CollectionsMarshal.AsSpan(_palette);
    public int BitsPerEntry => _indices?.BitsPerEntry ?? 0;
    public bool IsUniform => _palette.Count == 1;

    public static int IndexOf(int x, int y, int z) => (y * Edge + z) * Edge + x;

    public BlockStateId this[int x, int y, int z]
    {
        get => Get(IndexOf(x, y, z));
        set => Set(IndexOf(x, y, z), value);
    }

    public BlockStateId Get(int index)
    {
        CheckIndex(index);
        if (_indices is null) return _palette[0];
        return _palette[_indices[index]];
    }

    public void Set(int index, BlockStateId state)
    {
        CheckIndex(index);
        int pi = PaletteIndexFor(state);
        if (_indices is null)
        {
            if (pi == 0) return;
            _indices = new PackedArray(Volume, BitsFor(_palette.Count));
        }
        _indices[index] = pi;
    }

    /// <summary>Count of cells whose state is not None.</summary>
    public int CountNonNone()
    {
        if (_indices is null) return _palette[0].IsNone ? 0 : Volume;
        int count = 0;
        for (int i = 0; i < Volume; i++)
            if (!_palette[_indices[i]].IsNone) count++;
        return count;
    }

    private int PaletteIndexFor(BlockStateId state)
    {
        if (_paletteIndex.TryGetValue(state.Value, out int existing)) return existing;

        int index = _palette.Count;
        _palette.Add(state);
        _paletteIndex[state.Value] = index;

        int needed = BitsFor(_palette.Count);
        if (_indices is not null && needed != _indices.BitsPerEntry)
            _indices = _indices.Resize(needed);
        return index;
    }

    /// <summary>Bits needed for a palette of the given size: 0, 1, 2, 4, 8 or 16.</summary>
    public static int BitsFor(int paletteSize)
    {
        if (paletteSize <= 1) return 0;
        int raw = MathX.Log2Ceil(paletteSize);
        if (raw <= 1) return 1;
        if (raw <= 2) return 2;
        if (raw <= 4) return 4;
        if (raw <= 8) return 8;
        return 16;
    }

    private static void CheckIndex(int index)
    {
        if ((uint)index >= Volume) throw new ArgumentOutOfRangeException(nameof(index));
    }
}
