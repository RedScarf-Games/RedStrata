using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// Immutable, fully materialised natural terrain (material and fluid) of one 16x16 chunk column over the whole
/// layout height. Safe to read from any thread after construction.
/// Storage is per 16-cell section: either a uniform (material, fluid) pair or a dense array of 4096 entries
/// indexed <c>(localY * 16 + localZ) * 16 + localX</c>; the fluid array is null when the section has no fluid.
/// </summary>
public sealed class TerrainColumn
{
    private const int SectionCells = WorldLayout.ChunkSize * WorldLayout.ChunkSize * WorldLayout.SectionHeight;

    private readonly ushort[]?[] _materials;
    private readonly ushort[]?[] _fluids;
    private readonly ushort[] _uniformMaterial;
    private readonly ushort[] _uniformFluid;

    // Natural heights with a fraction (Fixed.Raw) per column z * 16 + x, 0 where the top is full. Null when no column has one.
    private int[]? _surfaces;
    private bool[]? _sectionHasFill;

    private TerrainColumn(int cx, int cz, int minY, int sectionCount)
    {
        ChunkX = cx;
        ChunkZ = cz;
        MinY = minY;
        SectionCount = sectionCount;
        _materials = new ushort[]?[sectionCount];
        _fluids = new ushort[]?[sectionCount];
        _uniformMaterial = new ushort[sectionCount];
        _uniformFluid = new ushort[sectionCount];
    }

    /// <summary>Chunk X of this column.</summary>
    public int ChunkX { get; }

    /// <summary>Chunk Z of this column.</summary>
    public int ChunkZ { get; }

    /// <summary>Lowest cell Y covered.</summary>
    public int MinY { get; }

    /// <summary>Number of 16-cell sections.</summary>
    public int SectionCount { get; }

    /// <summary>Number of sections stored as dense arrays (not uniform).</summary>
    public int NonUniformSections { get; private set; }

    /// <summary>Bytes held by the dense section arrays.</summary>
    public int ArrayBytes { get; private set; }

    /// <summary>Natural material at local x/z (0..15) and absolute y, which must lie inside the layout.</summary>
    public MaterialId MaterialAt(int lx, int y, int lz)
    {
        int s = (y - MinY) >> 4;
        ushort[]? dense = _materials[s];
        return new MaterialId(dense == null ? _uniformMaterial[s] : dense[(((y - MinY) & 15) * 16 + lz) * 16 + lx]);
    }

    /// <summary>Natural fluid at local x/z (0..15) and absolute y, which must lie inside the layout.</summary>
    public MaterialId FluidAt(int lx, int y, int lz)
    {
        int s = (y - MinY) >> 4;
        ushort[]? dense = _fluids[s];
        return new MaterialId(dense == null ? _uniformFluid[s] : dense[(((y - MinY) & 15) * 16 + lz) * 16 + lx]);
    }

    /// <summary><see cref="CellInfo.Fill"/> of the natural land at local x/z (0..15) and absolute y.</summary>
    public byte FillAt(int lx, int y, int lz)
    {
        if (_surfaces == null) return 0;
        int surface = _surfaces[lz * WorldLayout.ChunkSize + lx];
        return surface >> Fixed.Shift == y ? (byte)surface : (byte)0;
    }

    /// <summary>Natural heights with a fraction as <see cref="Fixed.Raw"/>, one per column; empty when a section has none.</summary>
    internal ReadOnlySpan<int> SurfacesIn(int section) =>
        _sectionHasFill != null && _sectionHasFill[section] ? _surfaces : ReadOnlySpan<int>.Empty;

    /// <summary>Y of the highest cell with land at local x/z, or false when the column has none.</summary>
    internal bool TryGetTopCell(int lx, int lz, out int y)
    {
        for (int s = SectionCount - 1; s >= 0; s--)
        {
            y = MinY + (s * WorldLayout.SectionHeight) + WorldLayout.SectionHeight - 1;
            ushort[]? dense = _materials[s];
            if (dense == null)
            {
                if (_uniformMaterial[s] != 0) return true;
                continue;
            }

            for (int i = SectionCells - (WorldLayout.ChunkSize * WorldLayout.ChunkSize) + (lz * WorldLayout.ChunkSize) + lx; i >= 0; i -= WorldLayout.ChunkSize * WorldLayout.ChunkSize)
            {
                if (dense[i] != 0) return true;
                y--;
            }
        }

        y = 0;
        return false;
    }

    /// <summary>
    /// Bulk view of one section, with cells indexed <c>(localY * 16 + localZ) * 16 + localX</c>. An empty span means
    /// that layer is uniform and its value is in <paramref name="uniformMaterial"/> or <paramref name="uniformFluid"/>.
    /// </summary>
    internal void GetSection(int section, out ReadOnlySpan<ushort> materials, out ReadOnlySpan<ushort> fluids,
        out ushort uniformMaterial, out ushort uniformFluid)
    {
        materials = _materials[section];
        fluids = _fluids[section];
        uniformMaterial = _uniformMaterial[section];
        uniformFluid = _uniformFluid[section];
    }

    /// <summary>Whether <paramref name="y"/> lies inside this column's vertical range.</summary>
    public bool ContainsY(int y) => y >= MinY && y < MinY + SectionCount * WorldLayout.SectionHeight;

    /// <summary>Generates the column from <paramref name="field"/>. Pure; safe on worker threads.</summary>
    internal static TerrainColumn Generate(IBaseField field, WorldLayout layout, MaterialRegistry? materials, int cx, int cz)
    {
        int sections = layout.SectionCount;
        var column = new TerrainColumn(cx, cz, layout.MinY, sections);
        var mats = new ushort[sections][];
        var fluids = new ushort[sections][];
        for (int s = 0; s < sections; s++)
        {
            mats[s] = new ushort[SectionCells];
            fluids[s] = new ushort[SectionCells];
        }

        var sample = default(ColumnSample);
        for (int lz = 0; lz < WorldLayout.ChunkSize; lz++)
        {
            for (int lx = 0; lx < WorldLayout.ChunkSize; lx++)
            {
                int x = cx * WorldLayout.ChunkSize + lx;
                int z = cz * WorldLayout.ChunkSize + lz;
                field.SampleColumn(x, z, ref sample);
                for (int i = 0; i < sections * WorldLayout.SectionHeight; i++)
                {
                    int y = layout.MinY + i;
                    int index = (((i & 15) * 16) + lz) * 16 + lx;
                    mats[i >> 4][index] = field.MaterialAt(x, y, z, in sample).Value;
                    fluids[i >> 4][index] = field.FluidAt(x, y, z, in sample).Value;
                }

                int floor = sample.Surface.FloorCell;
                if (materials != null && layout.ContainsY(floor) && NaturalFill(field, materials, layout, x, floor, z, in sample) != 0)
                {
                    column._surfaces ??= new int[WorldLayout.ChunkSize * WorldLayout.ChunkSize];
                    column._sectionHasFill ??= new bool[sections];
                    column._surfaces[(lz * WorldLayout.ChunkSize) + lx] = sample.Surface.Raw;
                    column._sectionHasFill[(floor - layout.MinY) >> 4] = true;
                }
            }
        }

        for (int s = 0; s < sections; s++)
        {
            bool matUniform = IsUniform(mats[s]);
            bool fluidUniform = IsUniform(fluids[s]);
            column._uniformMaterial[s] = mats[s][0];
            column._uniformFluid[s] = fluids[s][0];
            if (!matUniform)
            {
                column._materials[s] = mats[s];
                column.ArrayBytes += SectionCells * sizeof(ushort);
            }

            if (!fluidUniform)
            {
                column._fluids[s] = fluids[s];
                column.ArrayBytes += SectionCells * sizeof(ushort);
            }

            if (!matUniform || !fluidUniform)
            {
                column.NonUniformSections++;
            }
        }

        return column;
    }

    /// <summary>
    /// Height of generated land in the cell y, see <see cref="CellInfo.Fill"/>: the fraction of the surface, where the land is
    /// <see cref="MaterialFlags.Layered"/> and nothing lies on it.
    /// </summary>
    internal static byte NaturalFill(IBaseField field, MaterialRegistry materials, WorldLayout layout, int x, int y, int z, in ColumnSample sample)
    {
        byte fraction = (byte)sample.Surface.Raw;
        return fraction != 0 && sample.Surface.FloorCell == y && materials.IsLayered(field.MaterialAt(x, y, z, in sample))
            && (!layout.ContainsY(y + 1) || field.MaterialAt(x, y + 1, z, in sample).IsAir)
            ? fraction
            : (byte)0;
    }

    private static bool IsUniform(ushort[] values)
    {
        ushort first = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] != first)
            {
                return false;
            }
        }

        return true;
    }
}
