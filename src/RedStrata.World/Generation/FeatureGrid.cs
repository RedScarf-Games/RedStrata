using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Generation;

/// <summary>A feature placed by a <see cref="FeatureGrid"/> cell.</summary>
public readonly record struct Feature(int CellX, int CellZ, int X, int Z, ulong Seed);

/// <summary>
/// Deterministic jittered-grid placement. Each cell holds at most one feature, placed by hashing the cell
/// coordinates with the salt. Works with negative coordinates (floor division).
/// </summary>
public sealed class FeatureGrid
{
    private readonly ulong _salt;
    private readonly double _probability;

    public FeatureGrid(int cellSize, ulong salt, double probability)
    {
        if (cellSize <= 0) throw new ArgumentOutOfRangeException(nameof(cellSize));
        if (!(probability >= 0.0 && probability <= 1.0)) throw new ArgumentOutOfRangeException(nameof(probability));
        CellSize = cellSize;
        _salt = salt;
        _probability = probability;
    }

    public int CellSize { get; }

    /// <summary>Cell index containing a coordinate (floor division, so -1 is in cell -1).</summary>
    public int CellOf(int coord) => MathX.FloorDiv(coord, CellSize);

    /// <summary>Returns the feature of a cell, if the cell has one.</summary>
    public bool TryGetFeature(int cellX, int cellZ, out Feature feature)
    {
        ulong h = Hash64.Mix2(_salt, cellX, cellZ);
        if (Hash64.ToUnit(h) >= _probability)
        {
            feature = default;
            return false;
        }
        int ox = Hash64.Below(Hash64.Mix(h, 1), CellSize);
        int oz = Hash64.Below(Hash64.Mix(h, 2), CellSize);
        feature = new Feature(cellX, cellZ, cellX * CellSize + ox, cellZ * CellSize + oz, Hash64.Mix(h, 3));
        return true;
    }

    /// <summary>
    /// Writes every feature in the cells overlapping the square [x-radius, x+radius] x [z-radius, z+radius].
    /// Returns the count written. Throws if <paramref name="buffer"/> is too small.
    /// </summary>
    public int Collect(int x, int z, int radius, Span<Feature> buffer)
    {
        if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        int minCx = CellOf(x - radius), maxCx = CellOf(x + radius);
        int minCz = CellOf(z - radius), maxCz = CellOf(z + radius);
        int count = 0;
        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                if (!TryGetFeature(cx, cz, out Feature f)) continue;
                if (count == buffer.Length) throw new ArgumentException("Buffer too small for the features in range.", nameof(buffer));
                buffer[count++] = f;
            }
        }
        return count;
    }
}
