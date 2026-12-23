using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace RedStrata.World;

/// <summary>Identity and version of a generator. Bump Version whenever generated output changes.</summary>
public readonly record struct GeneratorKey(string Name, int Version)
{
    public ulong Hash => Hash64.Mix(Hash64.Of(Name), Version);
    public override string ToString() => Name + "@v" + Version;
}

/// <summary>Half-open vertical interval [Bottom, Top) of empty space inside a column.</summary>
public readonly record struct Cavity(int Bottom, int Top);

/// <summary>
/// Natural (generated) description of one column. Fixed capacity so it lives on the stack and in caches.
/// </summary>
public struct ColumnSample
{
    public const int MaxCavities = 4;

    /// <summary>Surface height. Cells below Surface.FloorCell are solid; a fractional remainder makes the surface cell partially solid.</summary>
    public Fixed Surface;
    /// <summary>Fluid surface height. Empty cells below it (and not in a cavity) are filled with fluid.</summary>
    public Fixed FluidSurface;
    public ushort Biome;
    public int CavityCount;
    private Cavity _c0, _c1, _c2, _c3;

    public void Clear()
    {
        Surface = default;
        FluidSurface = default;
        Biome = 0;
        CavityCount = 0;
        _c0 = _c1 = _c2 = _c3 = default;
    }

    public readonly Cavity GetCavity(int index) => index switch
    {
        0 => _c0,
        1 => _c1,
        2 => _c2,
        3 => _c3,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    /// <summary>Adds a cavity, keeping the list sorted by bottom. Rejects empty, overlapping or overflowing intervals.</summary>
    public bool AddCavity(int bottom, int top)
    {
        if (top <= bottom || CavityCount == MaxCavities) return false;
        for (int i = 0; i < CavityCount; i++)
        {
            Cavity c = GetCavity(i);
            if (bottom < c.Top && c.Bottom < top) return false;
        }
        int pos = CavityCount;
        while (pos > 0 && GetCavity(pos - 1).Bottom > bottom)
        {
            SetCavity(pos, GetCavity(pos - 1));
            pos--;
        }
        SetCavity(pos, new Cavity(bottom, top));
        CavityCount++;
        return true;
    }

    public readonly bool InCavity(int y)
    {
        for (int i = 0; i < CavityCount; i++)
        {
            Cavity c = GetCavity(i);
            if (y >= c.Bottom && y < c.Top) return true;
        }
        return false;
    }

    private void SetCavity(int index, Cavity c)
    {
        switch (index)
        {
            case 0: _c0 = c; break;
            case 1: _c1 = c; break;
            case 2: _c2 = c; break;
            case 3: _c3 = c; break;
            default: throw new ArgumentOutOfRangeException(nameof(index));
        }
    }
}

/// <summary>
/// Procedural natural terrain. Must be pure and deterministic: the same inputs always give the same output on
/// every platform, and it must not use wall-clock time, global mutable state or hash-order iteration.
/// </summary>
public interface IBaseField
{
    GeneratorKey Key { get; }

    /// <summary>Fills the natural column at (x, z).</summary>
    void SampleColumn(int x, int z, ref ColumnSample sample);

    /// <summary>
    /// Natural solid material at a cell (air when empty). A cell at Surface.FloorCell with a fractional surface
    /// is solid, and collision uses the fraction as its height.
    /// </summary>
    MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample);

    /// <summary>Natural fluid at a cell (air when none).</summary>
    MaterialId FluidAt(int x, int y, int z, in ColumnSample sample);
}

/// <summary>Direct-mapped, bounded cache of column samples for one base field. Not thread-safe: one per worker.</summary>
public sealed class ColumnCache
{
    private readonly long[] _keys;
    private readonly ColumnSample[] _samples;
    private readonly bool[] _valid;
    private readonly int _mask;
    private IBaseField? _owner;

    public ColumnCache(int capacity = 4096)
    {
        if (capacity < 1 || (capacity & (capacity - 1)) != 0)
            throw new ArgumentException("Capacity must be a positive power of two.", nameof(capacity));
        _keys = new long[capacity];
        _samples = new ColumnSample[capacity];
        _valid = new bool[capacity];
        _mask = capacity - 1;
    }

    public int Capacity => _keys.Length;
    public long Hits { get; private set; }
    public long Misses { get; private set; }

    public void Sample(IBaseField field, int x, int z, out ColumnSample sample)
    {
        if (!ReferenceEquals(_owner, field))
        {
            Clear();
            _owner = field;
        }
        long key = MathX.Pack(x, z);
        int slot = (int)(Hash64.Mix(0x51ED2701UL, key) & (ulong)_mask);
        if (_valid[slot] && _keys[slot] == key)
        {
            Hits++;
            sample = _samples[slot];
            return;
        }
        field.SampleColumn(x, z, ref _samples[slot]);
        _keys[slot] = key;
        _valid[slot] = true;
        Misses++;
        sample = _samples[slot];
    }

    public void Clear() => Array.Clear(_valid);
}
