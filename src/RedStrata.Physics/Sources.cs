using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics;

/// <summary>Provides static voxel collision boxes. World (or any voxel store) implements this through an adapter.</summary>
public interface ICollisionSource
{
    /// <summary>Appends every collision box that intersects <paramref name="region"/> to <paramref name="into"/>.</summary>
    void CollectBoxes(in Aabb region, List<Aabb> into);

    /// <summary>True when <see cref="IsSolid"/> is an accurate, cheap query and may be used to skip empty cells.</summary>
    bool CanQueryCells => false;

    /// <summary>Whether the cell contains any collision box. Only consulted when <see cref="CanQueryCells"/> is true.</summary>
    bool IsSolid(Int3 cell) => false;

    /// <summary>
    /// Some land has a sloped top, so <see cref="TryGround"/> is worth a call. A source that wraps another one passes both on; else bodies
    /// stand on the boxes, at the lowest corner of each slope.
    /// </summary>
    bool HasSlopes => false;

    /// <summary>
    /// The top of the land in a column from a height down, or above that height when it lies inside the land. <see cref="CollectBoxes"/>
    /// gives the same column as a box up to <see cref="GroundTop.Lowest"/>.
    /// </summary>
    /// <param name="x">Column.</param>
    /// <param name="z">Column.</param>
    /// <param name="y">Height to begin at.</param>
    /// <param name="down">How far below it to look, in metres.</param>
    /// <param name="top">The top. It can be flat.</param>
    /// <returns>False when the first thing in the column is no land of this kind, or there is nothing.</returns>
    bool TryGround(int x, int z, double y, double down, out GroundTop top)
    {
        top = default;
        return false;
    }
}

/// <summary>Result of sampling a fluid volume.</summary>
public readonly struct FluidSample
{
    public readonly double SurfaceY;
    public readonly double Density;

    public FluidSample(double surfaceY, double density)
    {
        SurfaceY = surfaceY;
        Density = density;
    }
}

/// <summary>Answers fluid queries at a world point.</summary>
public interface IFluidSource
{
    /// <summary>Returns true and the surface height and density when <paramref name="point"/> lies in fluid.</summary>
    bool Sample(Double3 point, out FluidSample sample);
}

/// <summary>A single axis-aligned fluid volume with a flat surface at its top.</summary>
public sealed class BoxFluidSource : IFluidSource
{
    private readonly Aabb _volume;
    private readonly double _density;

    public BoxFluidSource(Aabb volume, double density)
    {
        if (!(density >= 0) || !double.IsFinite(density)) throw new ArgumentOutOfRangeException(nameof(density));
        _volume = volume;
        _density = density;
    }

    public bool Sample(Double3 point, out FluidSample sample)
    {
        if (_volume.Contains(point))
        {
            sample = new FluidSample(_volume.Max.Y, _density);
            return true;
        }
        sample = default;
        return false;
    }
}

/// <summary>Collision source with no geometry.</summary>
public sealed class EmptyCollisionSource : ICollisionSource
{
    public static readonly EmptyCollisionSource Instance = new();

    private EmptyCollisionSource()
    {
    }

    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
    }
}

/// <summary>
/// Dense test grid of unit cells. Each cell is solid or empty and may carry a top height in (0, 1]
/// so that sub-metre slabs can be built. Solid cells produce a box [x,x+1] x [y,y+top] x [z,z+1].
/// </summary>
public sealed class GridCollisionSource : ICollisionSource
{
    private readonly int _sx;
    private readonly int _sy;
    private readonly int _sz;
    private readonly bool[] _solid;
    private double[]? _top;

    public GridCollisionSource(int sizeX, int sizeY, int sizeZ)
    {
        if (sizeX <= 0 || sizeY <= 0 || sizeZ <= 0) throw new ArgumentOutOfRangeException(nameof(sizeX));
        _sx = sizeX;
        _sy = sizeY;
        _sz = sizeZ;
        _solid = new bool[sizeX * sizeY * sizeZ];
    }

    public bool CanQueryCells => true;

    public bool InBounds(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < _sx && y < _sy && z < _sz;

    public void SetSolid(int x, int y, int z, bool solid = true)
    {
        if (!InBounds(x, y, z)) throw new ArgumentOutOfRangeException(nameof(x));
        _solid[Index(x, y, z)] = solid;
    }

    public void SetTop(int x, int y, int z, double top)
    {
        if (!InBounds(x, y, z)) throw new ArgumentOutOfRangeException(nameof(x));
        if (!(top > 0 && top <= 1)) throw new ArgumentOutOfRangeException(nameof(top));
        _top ??= CreateTops(_solid.Length);
        _top[Index(x, y, z)] = top;
    }

    public bool IsSolid(Int3 cell) => InBounds(cell.X, cell.Y, cell.Z) && _solid[Index(cell.X, cell.Y, cell.Z)];

    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        int x0 = Math.Max(0, MathX.FloorToInt(region.Min.X));
        int y0 = Math.Max(0, MathX.FloorToInt(region.Min.Y));
        int z0 = Math.Max(0, MathX.FloorToInt(region.Min.Z));
        int x1 = Math.Min(_sx - 1, MathX.CeilToInt(region.Max.X) - 1);
        int y1 = Math.Min(_sy - 1, MathX.CeilToInt(region.Max.Y) - 1);
        int z1 = Math.Min(_sz - 1, MathX.CeilToInt(region.Max.Z) - 1);
        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    int i = Index(x, y, z);
                    if (!_solid[i]) continue;
                    double top = _top == null ? 1.0 : _top[i];
                    Aabb box = new Aabb(new Double3(x, y, z), new Double3(x + 1, y + top, z + 1));
                    if (box.Intersects(region)) into.Add(box);
                }
            }
        }
    }

    private int Index(int x, int y, int z) => (x * _sy + y) * _sz + z;

    private static double[] CreateTops(int length)
    {
        double[] tops = new double[length];
        Array.Fill(tops, 1.0);
        return tops;
    }
}
