using System;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.World;

namespace RedStrata.View;

/// <summary>
/// Makes and keeps the quads of a tile. The land of all tiles together is closed: wherever it ends, at the edge of a tile and around the place of the
/// near land, a wall goes down to the bottom of the world, and there is a floor under the near land. So neighbours may have any
/// resolution, and no ray from above the land gets through.
/// </summary>
internal sealed class FarTileMesher
{
    private const byte OpenSky = 0x0F;

    private readonly int _bottom;
    private readonly int _middle;
    private readonly int _minScale;
    private readonly SurfaceMesh _mesh = new();
    private readonly short[] _y = new short[FarSamples.Points * FarSamples.Points];

    // The tile in work.
    private FarSamples _samples = null!;
    private FarTile _tile = null!;
    private uint[] _cut = null!;
    private int _scale;
    private int _perCell;
    private int _step;

    public FarTileMesher(WorldLayout layout)
    {
        _bottom = layout.MinY * Fixed.UnitsPerMetre;
        _middle = _bottom + (layout.Height / 2 * Fixed.UnitsPerMetre);
        _minScale = 1;
        while (layout.Height / 2 * Fixed.UnitsPerMetre / _minScale > short.MaxValue)
        {
            _minScale *= 2; // heights have 16 bits, counted from the middle of the world
        }
    }

    /// <summary>Makes the mesh. Any thread, one at a time.</summary>
    /// <param name="tile">Place and size; nothing else of it is read.</param>
    /// <param name="samples">Of the tile.</param>
    /// <param name="cut">See <see cref="FarTile.Cut"/>.</param>
    public void Make(FarTile tile, FarSamples samples, uint[] cut)
    {
        (_tile, _samples, _cut) = (tile, samples, cut);
        _scale = Math.Max(_minScale, tile.Spacing / 2);
        _perCell = FarSamples.Quads / tile.Cells;
        _step = tile.Spacing * SurfaceVertex.UnitsPerMetre / _scale;
        FindHeights();
        _mesh.Clear();
        for (int j = 0; j < FarSamples.Quads; j++)
        {
            for (int i = 0; i < FarSamples.Quads; i++)
            {
                if (!IsCut(i, j))
                {
                    Land(i, j);
                }
            }
        }

        Floor();
        (_tile, _samples, _cut) = (null!, null!, null!);
    }

    /// <summary>Gives the mesh to the graphics card. Main thread.</summary>
    /// <returns>Its bytes.</returns>
    public int Upload(FarTile tile)
    {
        ReadOnlySpan<byte> bytes = _mesh.Bytes;
        tile.Mesh!.SetData(new Double3((double)tile.X * tile.Size, _middle / (double)Fixed.UnitsPerMetre, (double)tile.Z * tile.Size), _scale, bytes);
        return bytes.Length;
    }

    /// <summary>The near land has the place of a quad. Beyond the tile there is never anything.</summary>
    private bool IsCut(int i, int j) => (_cut[j / _perCell] >> (i / _perCell) & 1) != 0;

    private void Land(int i, int j)
    {
        if (_samples.IsVoid(i, j) && _samples.IsVoid(i + 1, j) && _samples.IsVoid(i, j + 1) && _samples.IsVoid(i + 1, j + 1))
        {
            return;
        }

        ref readonly VoxelAppearance look = ref LookOf(i, j);
        _mesh.Quad(Point(i, j, look), Point(i, j + 1, look), Point(i + 1, j + 1, look), Point(i + 1, j, look));
        if (Ends(i - 1, j))
        {
            Wall(i, j, i, j + 1, look);
        }

        if (Ends(i + 1, j))
        {
            Wall(i + 1, j + 1, i + 1, j, look);
        }

        if (Ends(i, j - 1))
        {
            Wall(i + 1, j, i, j, look);
        }

        if (Ends(i, j + 1))
        {
            Wall(i, j + 1, i + 1, j + 1, look);
        }
    }

    private bool Ends(int i, int j) => (uint)i >= FarSamples.Quads || (uint)j >= FarSamples.Quads || IsCut(i, j);

    /// <summary>The look at a corner that has one.</summary>
    private ref readonly VoxelAppearance LookOf(int i, int j)
    {
        for (int n = 0; n < 3; n++)
        {
            if (!_samples.IsVoid(i + (n & 1), j + (n >> 1)))
            {
                return ref _samples.Look(i + (n & 1), j + (n >> 1));
            }
        }

        return ref _samples.Look(i + 1, j + 1);
    }

    /// <summary>
    /// A wall with the front to the right of the way from the first to the second point, seen from above with +Z up. It is shaded like the
    /// land above it, so that a small step between two tiles is not seen.
    /// </summary>
    private void Wall(int i0, int j0, int i1, int j1, in VoxelAppearance look)
    {
        if (_samples.Height(i0, j0) > _bottom || _samples.Height(i1, j1) > _bottom)
        {
            int bottom = ToUnits(_bottom);
            _mesh.Quad(Point(i0, j0, look), Point(i0, j0, look, bottom), Point(i1, j1, look, bottom), Point(i1, j1, look));
        }
    }

    /// <summary>One quad for each row of cells side by side.</summary>
    private void Floor()
    {
        int cells = _tile.Cells, bottom = ToUnits(_bottom);
        for (int v = 0; v < cells; v++)
        {
            for (int u = 0; u < cells; u++)
            {
                int from = u;
                while (u < cells && HasFloor(u, v))
                {
                    u++;
                }

                if (u > from)
                {
                    int i0 = from * _perCell, i1 = u * _perCell, j0 = v * _perCell, j1 = j0 + _perCell;
                    ref readonly VoxelAppearance look = ref LookOf(i0, j0);
                    _mesh.Quad(Point(i0, j0, look, bottom), Point(i0, j1, look, bottom), Point(i1, j1, look, bottom), Point(i1, j0, look, bottom));
                }
            }
        }
    }

    private void FindHeights()
    {
        for (int j = 0; j < FarSamples.Points; j++)
        {
            for (int i = 0; i < FarSamples.Points; i++)
            {
                _y[(j * FarSamples.Points) + i] = (short)ToUnits(_samples.Height(i, j));
            }
        }
    }

    /// <summary>From 1/256 m to the units of the vertices, from the middle of the world. The nearest one; the scale is a power of two.</summary>
    private int ToUnits(int height) => (height - _middle + (_scale >> 1)) >> System.Numerics.BitOperations.Log2((uint)_scale);

    /// <summary>Not under a gap between islands, where the sky is right.</summary>
    private bool HasFloor(int u, int v)
    {
        int i = u * _perCell, j = v * _perCell;
        return (_cut[v] >> u & 1) != 0
            && !(_samples.IsVoid(i, j) && _samples.IsVoid(i + _perCell, j) && _samples.IsVoid(i, j + _perCell) && _samples.IsVoid(i + _perCell, j + _perCell));
    }

    private SurfaceVertex Point(int i, int j, in VoxelAppearance look) => Point(i, j, look, _y[(j * FarSamples.Points) + i]);

    private SurfaceVertex Point(int i, int j, in VoxelAppearance look, int y)
    {
        ReadOnlySpan<sbyte> n = _samples.Normal(i, j);
        return new SurfaceVertex(i * _step, y, j * _step, n[0], n[1], n[2], look.TopLayer, OpenSky, tint: look.Tint, emissive: look.Emissive);
    }
}
