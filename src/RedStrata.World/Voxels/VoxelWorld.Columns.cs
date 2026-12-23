using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

// Whole columns: spans to cells and back, and the real height of the land.
public sealed partial class VoxelWorld
{
    /// <inheritdoc />
    public TerrainSpan[] ColumnSpans(int x, int z) => ReadSpans(x, z).ToArray();

    /// <summary>
    /// Copies the spans of <see cref="ColumnSpans"/> without allocating. Returns their number, or -1, with
    /// <paramref name="output"/> unchanged, when it is too small; the height of the layout is always enough.
    /// </summary>
    public int CopySpans(int x, int z, Span<TerrainSpan> output)
    {
        ReadOnlySpan<TerrainSpan> spans = ReadSpans(x, z);
        if (spans.Length > output.Length) return -1;
        spans.CopyTo(output);
        return spans.Length;
    }

    private ReadOnlySpan<TerrainSpan> ReadSpans(int x, int z)
    {
        ColumnScratch column = Scratch();
        DecodeColumn(x, z, column);
        Span<TerrainSpan> spans = Encode(column);
        for (int i = 0; i < spans.Length; i++)
        {
            if (spans[i].Fill != 0 && !_materials.IsLayered(spans[i].Material)) spans[i] = spans[i].WithFill(0);
        }

        return spans;
    }

    /// <inheritdoc />
    public byte TerrainFill(Int3 cell)
    {
        if (!_layout.ContainsY(cell.Y)) return 0;
        TerrainAt(cell, out MaterialId material, out _);
        return _materials.IsLayered(material) ? RawFillAt(cell) : (byte)0;
    }

    /// <summary>
    /// Highest land of a column: terrain only, without blocks, objects and fluids. False when the column has none.
    /// </summary>
    /// <param name="x">Column.</param>
    /// <param name="z">Column.</param>
    /// <param name="top">Real height of the land.</param>
    /// <param name="material">Material of its top cell.</param>
    public bool TryGetSurface(int x, int z, out Fixed top, out MaterialId material)
    {
        if (!TryGetTopCell(x, z, out int y))
        {
            top = default;
            material = default;
            return false;
        }

        var cell = new Int3(x, y, z);
        TerrainAt(cell, out material, out _);
        byte fill = _materials.IsLayered(material) ? RawFillAt(cell) : (byte)0;
        top = new Fixed((y << Fixed.Shift) + (fill == 0 ? Fixed.UnitsPerMetre : fill));
        return true;
    }

    /// <summary>
    /// The block of 45 cells around a cell for <see cref="SmoothLand"/>. Costs as much as 45 calls of <see cref="Cell"/>.
    /// </summary>
    /// <param name="cell">The cell in the middle.</param>
    /// <param name="block">Gets <see cref="SmoothLand.BlockCells"/> cells.</param>
    public void CopySmoothCells(Int3 cell, Span<SmoothCell> block)
    {
        block = block[..SmoothLand.BlockCells];
        for (int z = -1; z <= 1; z++)
        {
            for (int y = -SmoothLand.ReachY; y <= SmoothLand.ReachY; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    CellInfo info = Cell(new Int3(cell.X + x, cell.Y + y, cell.Z + z));
                    block[SmoothLand.Index(x, y, z)] = SmoothCell.Of(in info, _materials);
                }
            }
        }
    }

    /// <summary>The body of the land in a cell, see <see cref="SmoothLand.Shape"/>. The last few hundred cells are remembered until an edit.</summary>
    public LandShape ShapeAt(Int3 cell)
    {
        KnownShape[] shapes = _shapes ??= new KnownShape[KnownShapes];
        ref KnownShape known = ref shapes[(cell.X & 7) | ((cell.Z & 7) << 3) | ((cell.Y & 3) << 6)];
        if (known.Version == _landVersion && known.Cell == cell) return known.Shape;
        Span<SmoothCell> block = stackalloc SmoothCell[SmoothLand.BlockCells];
        CopySmoothCells(cell, block);
        LandShape shape = SmoothLand.Shape(block);
        known = new KnownShape { Version = _landVersion, Cell = cell, Shape = shape };
        return shape;
    }

    private const int KnownShapes = 256;

    /// <summary>A step of a body asks for the same few cells several times, and the next step again.</summary>
    private KnownShape[]? _shapes;

    /// <summary>Goes up with every change of the chunks. 0 is the version of an entry never written.</summary>
    private ulong _landVersion = 1;

    private struct KnownShape
    {
        public ulong Version;
        public Int3 Cell;
        public LandShape Shape;
    }

    /// <summary>
    /// Lowest and highest <see cref="TryGetSurface"/> over a rectangle of columns, both corners included. False when a column has
    /// no land. For placement and levelling.
    /// </summary>
    public bool TryGetSurfaceRange(int minX, int minZ, int maxX, int maxZ, out Fixed low, out Fixed high)
    {
        if (maxX < minX || maxZ < minZ) throw new ArgumentException("The rectangle is empty.");
        int lowest = int.MaxValue;
        int highest = int.MinValue;
        for (long z = minZ; z <= maxZ; z++)
        {
            for (long x = minX; x <= maxX; x++)
            {
                if (!TryGetSurface((int)x, (int)z, out Fixed top, out _))
                {
                    low = default;
                    high = default;
                    return false;
                }

                lowest = Math.Min(lowest, top.Raw);
                highest = Math.Max(highest, top.Raw);
            }
        }

        low = new Fixed(lowest);
        high = new Fixed(highest);
        return true;
    }

    /// <summary>
    /// Earthwork: brings the highest land of a column to <paramref name="top"/>. Higher land and the fluid in it are cut away,
    /// then what is missing up to that height is raised with <paramref name="fill"/>, also when the cut ends in a cave. The layers
    /// below stay, and so do blocks, objects and placeholders of removed content. A column that ends up as it was generated is
    /// natural again.
    /// </summary>
    /// <remarks>
    /// A part of a cell needs a <see cref="MaterialFlags.Layered"/> material: when the land that is cut is not, the rest of its
    /// cell becomes <paramref name="fill"/>, and when that is not either, the height is rounded down to a full cell. The region
    /// must be loaded when a host stores this world; the call throws <see cref="InvalidOperationException"/> otherwise.
    /// </remarks>
    /// <param name="x">Column.</param>
    /// <param name="z">Column.</param>
    /// <param name="top">Wanted height, from the bottom to the top of the layout.</param>
    /// <param name="fill">Material that raises the land; air only cuts.</param>
    public void SetSurface(int x, int z, Fixed top, MaterialId fill)
    {
        RequireMaterial(fill, nameof(fill));
        int full = top.FloorCell - _layout.MinY;
        byte part = (byte)top.Raw;
        if (full < 0 || full > _layout.Height || (full == _layout.Height && part != 0))
        {
            throw new ArgumentOutOfRangeException(nameof(top), "Height " + top + " is outside " + _layout + ".");
        }

        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        CheckRegionEdit?.Invoke(WorldLayout.RegionOfChunk(pos), nameof(SetSurface));
        RememberColumn(x, z);
        ColumnScratch column = Scratch();
        DecodeColumn(x, z, column);
        CutTo(column, full, part, fill);
        if (!fill.IsAir) RaiseTo(column, full, part, fill);
        column.CloseCovered();

        int first = int.MaxValue;
        int last = -1;
        CompareColumn(column, ref first, ref last);
        DecodeGenerated(x, z, _before!);
        bool natural = column.SameAs(_before!);

        ChunkData? chunk = TryGetChunk(pos);
        bool hasRecord = chunk?.Overlay is { } overlay && overlay.HasRecord(ColumnOf(x, z));
        if (last < 0 && !(natural && hasRecord)) return;
        chunk ??= EnsureChunk(pos);
        if (!natural) WriteColumn(chunk, ColumnOf(x, z), Encode(column));
        else if (hasRecord) chunk.Overlay!.Remove(ColumnOf(x, z));
        Touch(chunk, pos, ChunkLayers.Terrain | ChunkLayers.Fluid);
        RaiseColumnEdited(x, z, first, last);
    }

    private void CutTo(ColumnScratch column, int full, byte part, MaterialId fill)
    {
        for (int i = part == 0 ? full : full + 1; i < column.Height; i++)
        {
            if (!column.Materials[i].IsAir && !IsKept(column, i)) column.Set(i, default, default, 0);
        }

        if (part == 0 || column.Materials[full].IsAir || IsKept(column, full)) return;
        bool layered = _materials.IsLayered(column.Materials[full]);
        if (layered && column.Fills[full] != 0 && column.Fills[full] <= part) return;
        if (layered) column.Fills[full] = part;
        else if (_materials.IsLayered(fill)) column.Set(full, fill, column.Fluids[full], part);
        else column.Set(full, default, default, 0);
    }

    private void RaiseTo(ColumnScratch column, int full, byte part, MaterialId fill)
    {
        int top = column.Height - 1;
        while (top >= 0 && column.Materials[top].IsAir) top--;
        if (top > full) return; // a placeholder that a cut leaves
        if (top >= 0 && column.Fills[top] != 0 && _materials.IsLayered(column.Materials[top]) && !IsKept(column, top))
        {
            column.Fills[top] = top < full ? (byte)0 : part;
        }

        for (int i = top + 1; i < full; i++)
        {
            if (!IsKept(column, i)) column.Set(i, fill, default, 0);
        }

        if (top < full && part != 0 && _materials.IsLayered(fill) && !IsKept(column, full)) column.Set(full, fill, default, part);
    }

    /// <summary>True for a cell with a placeholder of removed content, which only <see cref="Excavate"/> may change.</summary>
    private bool IsKept(ColumnScratch column, int i) => _materials.IsMissing(column.Materials[i]) || _materials.IsMissing(column.Fluids[i]);

    /// <summary>
    /// Puts back the fill of a cell that an undone edit had covered. No write in the sense of <see cref="CellWritten"/>: it does
    /// not say what the cell holds, so in a region that is not loaded the stored cell wins.
    /// </summary>
    internal void RestoreFill(Int3 cell, byte fill)
    {
        if (TerrainFill(cell) == fill) return;
        TerrainAt(cell, out MaterialId material, out MaterialId fluid);
        WriteSpan(cell, material, fluid, fill, report: false);
    }

    private CellInfo PartCell(Int3 cell, MaterialId material, MaterialId fluid, int objectId) =>
        new(material, default, fluid, objectId) { Fill = RawFillAt(cell) };

    /// <summary>The stored fill of a cell with land, for a layered material. See <see cref="ColumnScratch.Fills"/>.</summary>
    private byte RawFillAt(Int3 cell)
    {
        ChunkPos pos = WorldLayout.ChunkOf(cell);
        ColumnOverlay? overlay = TryGetChunk(pos)?.Overlay;
        int column = ColumnOf(cell.X, cell.Z);
        if (overlay != null && overlay.HasRecord(column))
        {
            return overlay.HasFills && overlay.TryGetSpanAt(column, cell.Y, out TerrainSpan span) && span.Top == cell.Y + 1 ? span.Fill : (byte)0;
        }

        if (Terrain != null && Terrain.TryGetColumn(pos.X, pos.Z, out TerrainColumn? terrain))
        {
            return terrain!.FillAt(WorldLayout.CellToLocal(cell.X), cell.Y, WorldLayout.CellToLocal(cell.Z));
        }

        _cache.Sample(_field, cell.X, cell.Z, out ColumnSample sample);
        return TerrainColumn.NaturalFill(_field, _materials, _layout, cell.X, cell.Y, cell.Z, in sample);
    }

    private bool TryGetTopCell(int x, int z, out int y)
    {
        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        ColumnOverlay? overlay = TryGetChunk(pos)?.Overlay;
        int column = ColumnOf(x, z);
        if (overlay != null && overlay.HasRecord(column))
        {
            ReadOnlySpan<ulong> spans = overlay.GetSpans(column);
            for (int i = spans.Length - 1; i >= 0; i--)
            {
                var span = new TerrainSpan(spans[i]);
                if (span.Material.IsAir) continue;
                y = span.Top - 1;
                return true;
            }

            y = 0;
            return false;
        }

        if (Terrain != null && Terrain.TryGetColumn(pos.X, pos.Z, out TerrainColumn? terrain))
        {
            return terrain!.TryGetTopCell(WorldLayout.CellToLocal(x), WorldLayout.CellToLocal(z), out y);
        }

        _cache.Sample(_field, x, z, out ColumnSample sample);
        for (y = _layout.MaxY - 1; y >= _layout.MinY; y--)
        {
            if (!_field.MaterialAt(x, y, z, in sample).IsAir) return true;
        }

        return false;
    }

    private ColumnScratch Scratch() => _scratch ??= new ColumnScratch(_layout.Height);

    /// <summary>Fills the cells of a column from the overlay if it has a record, else from the base field.</summary>
    private void DecodeColumn(int x, int z, ColumnScratch into)
    {
        ColumnOverlay? overlay = TryGetChunk(WorldLayout.ChunkOf(x, z))?.Overlay;
        int column = ColumnOf(x, z);
        if (overlay == null || !overlay.HasRecord(column))
        {
            DecodeGenerated(x, z, into);
            return;
        }

        into.Clear();
        ReadOnlySpan<ulong> spans = overlay.GetSpans(column);
        ReadOnlySpan<byte> fills = overlay.GetFills(column);
        for (int i = 0; i < spans.Length; i++)
        {
            into.Set(_layout, new TerrainSpan(spans[i], fills.IsEmpty ? (byte)0 : fills[i]));
        }
    }

    private void DecodeGenerated(int x, int z, ColumnScratch into)
    {
        Array.Clear(into.Fills);
        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        if (Terrain != null && Terrain.TryGetColumn(pos.X, pos.Z, out TerrainColumn? terrain))
        {
            int lx = WorldLayout.CellToLocal(x);
            int lz = WorldLayout.CellToLocal(z);
            for (int i = 0; i < into.Height; i++)
            {
                int y = _layout.MinY + i;
                into.Set(i, terrain!.MaterialAt(lx, y, lz), terrain.FluidAt(lx, y, lz), terrain.FillAt(lx, y, lz));
            }

            return;
        }

        _cache.Sample(_field, x, z, out ColumnSample sample);
        for (int i = 0; i < into.Height; i++)
        {
            int y = _layout.MinY + i;
            into.Materials[i] = _field.MaterialAt(x, y, z, in sample);
            into.Fluids[i] = _field.FluidAt(x, y, z, in sample);
        }

        int floor = sample.Surface.FloorCell;
        if (_layout.ContainsY(floor))
        {
            into.Fills[floor - _layout.MinY] = TerrainColumn.NaturalFill(_field, _materials, _layout, x, floor, z, in sample);
        }
    }

    /// <summary>
    /// Encodes a column as full-height, merged spans (air runs included). They are valid until the next call. The fill of land
    /// that something lies on is dropped.
    /// </summary>
    private Span<TerrainSpan> Encode(ColumnScratch column)
    {
        column.CloseCovered();
        int height = column.Height;
        if (_scratchRuns.Length < height) _scratchRuns = new TerrainSpan[height];
        MaterialId[] materials = column.Materials;
        MaterialId[] fluids = column.Fluids;
        int count = 0;
        int start = 0;
        for (int i = 1; i <= height; i++)
        {
            if (i < height && materials[i] == materials[start] && fluids[i] == fluids[start]) continue;
            TerrainSpan span = TerrainSpan.Make(_layout.MinY + start, _layout.MinY + i, materials[start], fluids[start]);
            byte fill = column.Fills[i - 1];
            _scratchRuns[count++] = fill == 0 ? span : span.WithFill(fill);
            start = i;
        }

        return _scratchRuns.AsSpan(0, count);
    }

    /// <summary>The spans without fills that mean nothing: on air, under other land, or of a material that is not layered.</summary>
    private ReadOnlySpan<TerrainSpan> WithValidFills(ReadOnlySpan<TerrainSpan> spans)
    {
        TerrainSpan[]? copy = null;
        for (int i = 0; i < spans.Length; i++)
        {
            TerrainSpan span = spans[i];
            if (span.Fill == 0) continue;
            bool covered = i + 1 < spans.Length && spans[i + 1].Bottom == span.Top && !spans[i + 1].Material.IsAir;
            if (!covered && _materials.IsLayered(span.Material)) continue;
            copy ??= spans.ToArray();
            copy[i] = span.WithFill(0);
        }

        return copy ?? spans;
    }
}
