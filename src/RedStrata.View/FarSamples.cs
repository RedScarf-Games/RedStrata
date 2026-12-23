using System;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View;

/// <summary>What far terrain needs of a world on workers. The field may know edits, the rest never changes.</summary>
internal sealed record FarSource(IBaseField Field, WorldLayout Layout, MaterialRegistry Materials, AppearanceResolver Looks);

/// <summary>
/// Heights and looks of one far tile: 33 x 33 points, where the tiles on both sides have the same points on their common edge. Filled by
/// a worker, then read by the main thread. Pooled.
/// </summary>
internal sealed class FarSamples
{
    /// <summary>Quads along each side of a tile.</summary>
    public const int Quads = 32;

    /// <summary>Points along each side.</summary>
    public const int Points = Quads + 1;

    // One point more on every side, for the normals.
    private const int Grid = Points + 2;

    // Cells below the surface in which any land is found. Below that, under an open shaft, only land of 16 cells or more surely is.
    private const int FineDepth = 256;
    private const int CoarseStep = 16;

    // The tiles that meet the near land have points this close or closer, unless it reaches about 450 m. For smooth land their heights are those of its corners, which takes four columns.
    private const int ExactSpacing = 8;

    private readonly int[] _heights = new int[Grid * Grid];
    private readonly bool[] _void = new bool[Grid * Grid];
    private readonly VoxelAppearance[] _looks = new VoxelAppearance[Grid * Grid];
    private readonly sbyte[] _normals = new sbyte[Points * Points * 3];

    /// <summary>Height of a point, 0 to 32, in 1/256 m.</summary>
    public int Height(int i, int j) => _heights[Index(i, j)];

    /// <summary>There is neither land nor fluid at the point.</summary>
    public bool IsVoid(int i, int j) => _void[Index(i, j)];

    /// <summary>Look of what is on top at the point.</summary>
    public ref readonly VoxelAppearance Look(int i, int j) => ref _looks[Index(i, j)];

    /// <summary>Normal of the land at a point, three values with the length 127.</summary>
    public ReadOnlySpan<sbyte> Normal(int i, int j) => _normals.AsSpan(((j * Points) + i) * 3, 3);

    /// <summary>Worker thread.</summary>
    /// <param name="source">World.</param>
    /// <param name="x0">Column of point 0, 0.</param>
    /// <param name="z0">Column of point 0, 0.</param>
    /// <param name="spacing">Columns from one point to the next.</param>
    /// <param name="cancelled">Asked once per row. True ends the work; the content is of no use then.</param>
    public void Fill(FarSource source, long x0, long z0, int spacing, Func<bool> cancelled)
    {
        ColumnSample sample = default;
        bool exact = spacing <= ExactSpacing && source.Materials.HasSmooth;
        for (int j = 0; j < Grid; j++)
        {
            if (cancelled())
            {
                return;
            }

            int z = ToColumn(z0 + ((j - 1L) * spacing));
            for (int i = 0; i < Grid; i++)
            {
                int at = (j * Grid) + i;
                int x = ToColumn(x0 + ((i - 1L) * spacing));
                (int height, CellInfo top) = Top(source, x, z, ref sample);
                if (exact && SmoothCell.Of(in top, source.Materials).IsSmooth)
                {
                    height = SmoothHeight(source, x, z, height, top, ref sample);
                }

                _heights[at] = height;
                _void[at] = top == default;
                _looks[at] = _void[at] ? default : source.Looks(in top);
            }
        }

        FindNormals(spacing);
    }

    private static int ToColumn(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private static int Index(int i, int j) => ((j + 1) * Grid) + i + 1;

    /// <summary>
    /// Height at the corner of a column with the lowest x and z, which is where the point lies. It is the mean of the four columns around it
    /// unless there is a cliff.
    /// </summary>
    private static int SmoothHeight(FarSource source, int x, int z, int height, in CellInfo top, ref ColumnSample sample)
    {
        (IBaseField field, WorldLayout layout, MaterialRegistry materials, _) = source;
        Span<SmoothCell> block = stackalloc SmoothCell[SmoothLand.BlockCells];
        block.Clear();
        int y = (height - 1) >> Fixed.Shift; // the cell with the top
        for (int i = 0; i < 4; i++)
        {
            // The sample is still that of the first column.
            (int dx, int dz) = (-(i & 1), -(i >> 1));
            (int columnX, int columnZ) = (ToColumn((long)x + dx), ToColumn((long)z + dz));
            (int h, CellInfo cell) = i == 0 ? (height, top) : Land(source, columnX, columnZ, ref sample);
            int topCell = (h - 1) >> Fixed.Shift;
            for (int dy = -SmoothLand.ReachY; dy <= SmoothLand.ReachY && y + dy <= topCell; dy++)
            {
                CellInfo here = y + dy == topCell ? cell
                    : y + dy < layout.MinY ? default : new CellInfo(field.MaterialAt(columnX, y + dy, columnZ, in sample), default, default, 0);
                block[SmoothLand.Index(dx, dy, dz)] = SmoothCell.Of(in here, materials);
            }
        }

        return (y * Fixed.UnitsPerMetre) + SmoothLand.Shape(block).H00;
    }

    /// <summary>Height and content of the highest cell with land or fluid, as the near land shows it.</summary>
    private static (int Height, CellInfo Cell) Top(FarSource source, int x, int z, ref ColumnSample sample)
    {
        (int height, CellInfo cell) = Land(source, x, z, ref sample);
        (IBaseField field, WorldLayout layout, _, _) = source;
        int water = Math.Min(sample.FluidSurface.CeilCell, layout.MaxY);
        if (water > layout.MinY && water * Fixed.UnitsPerMetre > height)
        {
            MaterialId fluid = field.FluidAt(x, water - 1, z, in sample);
            if (!fluid.IsAir)
            {
                return (water * Fixed.UnitsPerMetre, new CellInfo(default, default, fluid, 0));
            }
        }

        return (height, cell);
    }

    /// <summary>Height and content of the highest cell with land. Without any it is the bottom of the world and nothing.</summary>
    private static (int Height, CellInfo Cell) Land(FarSource source, int x, int z, ref ColumnSample sample)
    {
        (IBaseField field, WorldLayout layout, MaterialRegistry materials, _) = source;
        field.SampleColumn(x, z, ref sample);
        int height = layout.MinY * Fixed.UnitsPerMetre;
        CellInfo cell = default;
        int surface = sample.Surface.FloorCell;
        int highest = Math.Min(surface, layout.MaxY - 1);
        for (int y = highest; y >= layout.MinY; y -= highest - y < FineDepth ? 1 : CoarseStep)
        {
            MaterialId material = field.MaterialAt(x, y, z, in sample);
            if (material.IsAir)
            {
                continue;
            }

            while (highest - y > FineDepth && field.MaterialAt(x, y + 1, z, in sample) is { IsAir: false } above)
            {
                (y, material) = (y + 1, above);
            }

            byte fill = y == surface && materials.IsLayered(material) ? (byte)sample.Surface.Raw : (byte)0;
            height = fill == 0 ? (y + 1) * Fixed.UnitsPerMetre : sample.Surface.Raw;
            cell = new CellInfo(material, default, default, 0) { Fill = fill };
            break;
        }

        return (height, cell);
    }

    private void FindNormals(int spacing)
    {
        double run = 2.0 * spacing * Fixed.UnitsPerMetre;
        for (int j = 0; j < Points; j++)
        {
            for (int i = 0; i < Points; i++)
            {
                double x = ((double)Height(i - 1, j) - Height(i + 1, j)) / run, z = ((double)Height(i, j - 1) - Height(i, j + 1)) / run;
                double scale = 127 / Math.Sqrt((x * x) + 1 + (z * z));
                int at = ((j * Points) + i) * 3;
                _normals[at] = (sbyte)Math.Round(x * scale);
                _normals[at + 1] = (sbyte)Math.Round(scale);
                _normals[at + 2] = (sbyte)Math.Round(z * scale);
            }
        }
    }
}
