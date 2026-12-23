using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// A reusable copy of every cell of one chunk column, filled by <see cref="VoxelWorld.TryCaptureColumn"/> so that
/// another thread can read it while the world keeps changing. It holds the immutable <see cref="TerrainColumn"/> by
/// reference and private copies of the overlay, block and object edits, so it shares no mutable data with the world.
/// Thread safety: there is no locking. The world's owner thread fills and clears it. It may then be handed to one
/// reader thread through a mechanism that publishes safely (<c>JobScheduler.Schedule</c>, a concurrent queue, a
/// thread start). From the hand-over until the reader hands it back the same way, only the reader may touch it.
/// </summary>
internal sealed class ColumnCells
{
    /// <summary>Cells in one section, indexed <c>y &lt;&lt; 8 | z &lt;&lt; 4 | x</c>.</summary>
    public const int SectionCells = BlockSection.Volume;

    // Largest buffer sizes kept for reuse. A bigger one is dropped at the next capture or Clear.
    internal const int MaxRetainedSpans = 8 * 1024;
    internal const int MaxRetainedBlockWords = 16 * 1024; // 16 sections at 16 bits per cell
    internal const int MaxRetainedPalette = 8 * 1024;
    internal const int MaxRetainedObjects = 4 * 1024;

    private const int Columns = ColumnOverlay.Columns;

    private TerrainColumn? _terrain;
    private int _sectionCount;
    private int _minY;

    // Overlay: the spans of column i are _spans[_spanStart[i].._spanStart[i + 1]]; an empty range means no record.
    private bool _hasOverlay;
    private int[] _spanStart = Array.Empty<int>();
    private ulong[] _spans = Array.Empty<ulong>();

    // Fill of each span; only valid with _hasFills.
    private bool _hasFills;
    private byte[] _fills = Array.Empty<byte>();

    // Blocks: _blocks[section].Bits is 0 for a section without blocks.
    private bool _hasBlocks;
    private BlockCopy[] _blocks = Array.Empty<BlockCopy>();
    private ulong[] _words = Array.Empty<ulong>();
    private PaletteEntry[] _palette = Array.Empty<PaletteEntry>();

    // Objects: those of section s are _objects[_objectStart[s].._objectStart[s + 1]].
    private bool _hasObjects;
    private int[] _objectStart = Array.Empty<int>();
    private ObjectCell[] _objects = Array.Empty<ObjectCell>();

    /// <summary>Chunk X of the captured column.</summary>
    public int ChunkX { get; private set; }

    /// <summary>Chunk Z of the captured column.</summary>
    public int ChunkZ { get; private set; }

    /// <summary>Bytes of array storage currently kept for edits.</summary>
    internal long RetainedBytes =>
        (_spanStart.Length + (long)_objectStart.Length) * sizeof(int)
        + (_spans.Length + (long)_words.Length) * sizeof(ulong)
        + _fills.Length + _palette.Length * 4L + _objects.Length * 8L + _blocks.Length * 12L;

    /// <summary>
    /// True when every cell of the section is known to equal <paramref name="cell"/>. False means "not known":
    /// read the section. Sections outside the layout are uniformly empty, as <see cref="VoxelWorld.Cell"/> reports.
    /// </summary>
    public bool TryGetUniform(int section, out CellInfo cell)
    {
        cell = default;
        TerrainColumn? terrain = _terrain;
        if (terrain == null)
        {
            return false;
        }

        if ((uint)section >= (uint)_sectionCount)
        {
            return true;
        }

        if ((_hasBlocks && _blocks[section].Bits != 0)
            || (_hasObjects && _objectStart[section + 1] != _objectStart[section]))
        {
            return false;
        }

        terrain.GetSection(section, out ReadOnlySpan<ushort> materials, out ReadOnlySpan<ushort> fluids,
            out ushort material, out ushort fluid);
        bool terrainUniform = materials.IsEmpty && fluids.IsEmpty && terrain.SurfacesIn(section).IsEmpty;
        if (!_hasOverlay)
        {
            if (!terrainUniform)
            {
                return false;
            }

            cell = new CellInfo(new MaterialId(material), default, new MaterialId(fluid), 0);
            return true;
        }

        // With an overlay, every column that still shows the base terrain and every column with a record must agree.
        bool known = false;
        ulong value = 0;
        for (int column = 0; column < Columns; column++)
        {
            int start = _spanStart[column];
            int end = _spanStart[column + 1];
            ulong found;
            if (start == end)
            {
                if (!terrainUniform)
                {
                    return false;
                }

                found = material | ((ulong)fluid << 16);
            }
            else if (!TryGetUniformSpans(start, end, section, out found))
            {
                return false;
            }

            if (known && found != value)
            {
                return false;
            }

            known = true;
            value = found;
        }

        cell = new CellInfo(new MaterialId((ushort)value), default, new MaterialId((ushort)(value >> 16)), 0);
        return true;
    }

    /// <summary>
    /// Writes the 4096 cells of one section, indexed <c>y &lt;&lt; 8 | z &lt;&lt; 4 | x</c> with y counted from the
    /// section's bottom. Each equals <see cref="VoxelWorld.Cell"/> at capture time.
    /// </summary>
    public void ReadSection(int section, Span<CellInfo> cells)
    {
        if (cells.Length != SectionCells)
        {
            throw new ArgumentException("A section holds exactly " + SectionCells + " cells.", nameof(cells));
        }

        TerrainColumn terrain = _terrain ?? throw new InvalidOperationException("No column is captured.");
        if ((uint)section >= (uint)_sectionCount)
        {
            cells.Clear();
            return;
        }

        // Same layer order as VoxelWorld.Cell: terrain (overlay, else base), then blocks, then objects.
        ReadTerrain(terrain, section, cells);
        if (_hasOverlay)
        {
            ApplyOverlay(section, cells);
        }

        if (_hasBlocks && _blocks[section].Bits != 0)
        {
            ApplyBlocks(in _blocks[section], cells);
        }

        if (_hasObjects)
        {
            for (int i = _objectStart[section]; i < _objectStart[section + 1]; i++)
            {
                ObjectCell o = _objects[i];
                cells[o.Index] = cells[o.Index] with { ObjectId = o.Entity };
            }
        }
    }

    /// <summary>Drops the terrain reference and the captured edits, keeping buffers of ordinary size for reuse.</summary>
    public void Clear()
    {
        _terrain = null;
        _sectionCount = 0;
        _minY = 0;
        ChunkX = 0;
        ChunkZ = 0;
        _hasOverlay = false;
        _hasFills = false;
        _hasBlocks = false;
        _hasObjects = false;
        Trim(ref _spans, MaxRetainedSpans);
        Trim(ref _fills, MaxRetainedSpans);
        Trim(ref _words, MaxRetainedBlockWords);
        Trim(ref _palette, MaxRetainedPalette);
        Trim(ref _objects, MaxRetainedObjects);
    }

    /// <summary>Starts a capture. Owner thread only; followed by the copy calls for whatever the chunk holds.</summary>
    internal void Begin(TerrainColumn terrain, int cx, int cz)
    {
        Clear();
        _terrain = terrain;
        _sectionCount = terrain.SectionCount;
        _minY = terrain.MinY;
        ChunkX = cx;
        ChunkZ = cz;
    }

    internal void CopyOverlay(ColumnOverlay overlay, MaterialRegistry materials)
    {
        if (overlay.RecordCount == 0)
        {
            return;
        }

        if (_spanStart.Length == 0)
        {
            _spanStart = new int[Columns + 1];
        }

        _hasFills = overlay.HasFills;
        int total = 0;
        for (int column = 0; column < Columns; column++)
        {
            _spanStart[column] = total;
            ReadOnlySpan<ulong> spans = overlay.GetSpans(column);
            if (spans.IsEmpty)
            {
                continue;
            }

            Reserve(ref _spans, total, spans.Length, MaxRetainedSpans);
            spans.CopyTo(_spans.AsSpan(total));
            if (_hasFills)
            {
                Reserve(ref _fills, total, spans.Length, MaxRetainedSpans);
                ReadOnlySpan<byte> fills = overlay.GetFills(column);
                for (int i = 0; i < fills.Length; i++)
                {
                    _fills[total + i] = fills[i] != 0 && materials.IsLayered(new TerrainSpan(spans[i]).Material) ? fills[i] : (byte)0;
                }
            }

            total += spans.Length;
        }

        _spanStart[Columns] = total;
        _hasOverlay = true;
    }

    internal void CopyBlocks(ReadOnlySpan<BlockSection?> sections, MaterialRegistry materials)
    {
        int words = 0;
        int entries = 0;
        for (int s = 0; s < _sectionCount; s++)
        {
            BlockSection? section = sections[s];
            PackedArray? indices = section?.Indices;

            // All-zero indices mean every cell points at palette entry 0, which is "no block".
            if (indices == null || indices.Words.IndexOfAnyExcept(0UL) < 0)
            {
                if (_hasBlocks)
                {
                    _blocks[s] = default;
                }

                continue;
            }

            if (!_hasBlocks)
            {
                if (_blocks.Length < _sectionCount)
                {
                    _blocks = new BlockCopy[_sectionCount];
                }

                _blocks.AsSpan(0, s).Clear();
                _hasBlocks = true;
            }

            ReadOnlySpan<ulong> source = indices.Words;
            Reserve(ref _words, words, source.Length, MaxRetainedBlockWords);
            source.CopyTo(_words.AsSpan(words));

            ReadOnlySpan<BlockStateId> palette = section!.Palette;
            Reserve(ref _palette, entries, palette.Length, MaxRetainedPalette);
            for (int i = 0; i < palette.Length; i++)
            {
                _palette[entries + i] = new PaletteEntry(palette[i], materials.BlockMaterial(palette[i]));
            }

            _blocks[s] = new BlockCopy(words, entries, indices.BitsPerEntry);
            words += source.Length;
            entries += palette.Length;
        }
    }

    internal void CopyObjects(Dictionary<int, int> objects)
    {
        if (objects.Count == 0)
        {
            return;
        }

        if (_objectStart.Length < _sectionCount + 1)
        {
            _objectStart = new int[_sectionCount + 1];
        }

        // Counting sort by section. Keys are y << 8 | local z << 4 | local x, with absolute y.
        Span<int> start = _objectStart.AsSpan(0, _sectionCount + 1);
        start.Clear();
        int height = _sectionCount * WorldLayout.SectionHeight;
        int total = 0;
        foreach (KeyValuePair<int, int> entry in objects)
        {
            int y = (entry.Key >> 8) - _minY;
            if ((uint)y < (uint)height)
            {
                start[y / WorldLayout.SectionHeight]++;
                total++;
            }
        }

        Reserve(ref _objects, 0, total, MaxRetainedObjects);
        int end = 0;
        for (int s = 0; s < _sectionCount; s++)
        {
            end += start[s];
            start[s] = end;
        }

        start[_sectionCount] = total;
        foreach (KeyValuePair<int, int> entry in objects)
        {
            int y = (entry.Key >> 8) - _minY;
            if ((uint)y < (uint)height)
            {
                int index = ((y & (WorldLayout.SectionHeight - 1)) << 8) | (entry.Key & 0xFF);
                _objects[--start[y / WorldLayout.SectionHeight]] = new ObjectCell(index, entry.Value);
            }
        }

        _hasObjects = true;
    }

    private void ReadTerrain(TerrainColumn terrain, int section, Span<CellInfo> cells)
    {
        ReadLayers(terrain, section, cells);
        ReadOnlySpan<int> surfaces = terrain.SurfacesIn(section);
        int bottom = _minY + section * WorldLayout.SectionHeight;
        for (int column = 0; column < surfaces.Length; column++)
        {
            int y = (surfaces[column] >> Fixed.Shift) - bottom;
            if ((byte)surfaces[column] == 0 || (uint)y >= WorldLayout.SectionHeight) continue;
            ref CellInfo cell = ref cells[(y << 8) | column];
            cell = cell with { Fill = (byte)surfaces[column] };
        }
    }

    private static void ReadLayers(TerrainColumn terrain, int section, Span<CellInfo> cells)
    {
        terrain.GetSection(section, out ReadOnlySpan<ushort> materials, out ReadOnlySpan<ushort> fluids,
            out ushort material, out ushort fluid);
        var uniformFluid = new MaterialId(fluid);
        if (!materials.IsEmpty)
        {
            materials = materials[..cells.Length];
            if (fluids.IsEmpty)
            {
                for (int i = 0; i < materials.Length; i++)
                {
                    cells[i] = new CellInfo(new MaterialId(materials[i]), default, uniformFluid, 0);
                }
            }
            else
            {
                fluids = fluids[..materials.Length];
                for (int i = 0; i < materials.Length; i++)
                {
                    cells[i] = new CellInfo(new MaterialId(materials[i]), default, new MaterialId(fluids[i]), 0);
                }
            }

            return;
        }

        var uniformMaterial = new MaterialId(material);
        if (fluids.IsEmpty)
        {
            cells.Fill(new CellInfo(uniformMaterial, default, uniformFluid, 0));
            return;
        }

        fluids = fluids[..cells.Length];
        for (int i = 0; i < fluids.Length; i++)
        {
            cells[i] = new CellInfo(uniformMaterial, default, new MaterialId(fluids[i]), 0);
        }
    }

    /// <summary>Replaces every column that has an overlay record: air outside its spans.</summary>
    private void ApplyOverlay(int section, Span<CellInfo> cells)
    {
        int bottom = _minY + section * WorldLayout.SectionHeight;
        for (int column = 0; column < Columns; column++)
        {
            int start = _spanStart[column];
            int end = _spanStart[column + 1];
            if (start == end)
            {
                continue;
            }

            // The column index (z * 16 + x) is the low byte of the cell index.
            for (int i = column; i < cells.Length; i += Columns)
            {
                cells[i] = default;
            }

            for (int n = start; n < end; n++)
            {
                var span = new TerrainSpan(_spans[n]);
                int first = Math.Max(span.Bottom - bottom, 0);
                int last = Math.Min(span.Top - bottom, WorldLayout.SectionHeight);
                if (first >= last)
                {
                    continue;
                }

                var value = new CellInfo(span.Material, default, span.Fluid, 0);
                for (int y = first; y < last; y++)
                {
                    cells[(y << 8) | column] = value;
                }

                if (_hasFills && _fills[n] != 0 && span.Top - bottom <= WorldLayout.SectionHeight)
                {
                    cells[((last - 1) << 8) | column] = value with { Fill = _fills[n] };
                }
            }
        }
    }

    /// <summary>The single (material | fluid &lt;&lt; 16) one overlaid column shows over a whole section, if it has one.</summary>
    private bool TryGetUniformSpans(int start, int end, int section, out ulong value)
    {
        int bottom = _minY + section * WorldLayout.SectionHeight;
        int top = bottom + WorldLayout.SectionHeight;
        value = 0;
        for (int n = start; n < end; n++)
        {
            var span = new TerrainSpan(_spans[n]);
            if (span.Top <= bottom || span.Bottom >= top)
            {
                continue;
            }

            ulong found = span.Material.Value | ((ulong)span.Fluid.Value << 16);
            if (span.Bottom <= bottom && span.Top >= top)
            {
                if (_hasFills && _fills[n] != 0 && span.Top == top) return false;
                value = found;
                return true;
            }

            // A span covering only part of the section is uniform only if it is air, like the gaps around it.
            if (found != 0)
            {
                return false;
            }
        }

        return true;
    }

    private void ApplyBlocks(in BlockCopy blocks, Span<CellInfo> cells)
    {
        int bits = blocks.Bits;
        int perWord = 64 / bits;
        ulong mask = (1UL << bits) - 1;
        ReadOnlySpan<ulong> words = _words.AsSpan(blocks.WordStart, PackedArray.WordCount(cells.Length, bits));
        for (int w = 0; w < words.Length; w++)
        {
            // Entry 0 is "no block", so the loop can stop at the last set entry of a word.
            ulong word = words[w];
            for (int i = w * perWord; word != 0; i++, word >>= bits)
            {
                int entry = (int)(word & mask);
                if (entry == 0)
                {
                    continue;
                }

                PaletteEntry p = _palette[blocks.PaletteStart + entry];
                if (!p.State.IsNone)
                {
                    cells[i] = new CellInfo(p.Material, p.State, cells[i].Fluid, 0); // objects come later
                }
            }
        }
    }

    private static void Trim<T>(ref T[] buffer, int maxRetained)
    {
        if (buffer.Length > maxRetained)
        {
            buffer = Array.Empty<T>();
        }
    }

    /// <summary>Makes room for <paramref name="count"/> items after the first <paramref name="used"/>.</summary>
    private static void Reserve<T>(ref T[] buffer, int used, int count, int maxRetained)
    {
        int required = used + count;
        if (required <= buffer.Length)
        {
            return;
        }

        // Doubling never pushes a buffer past the retained limit unless the column itself needs more than that.
        int size = Math.Max(required, Math.Min(Math.Max(buffer.Length * 2, 64), maxRetained));
        Array.Resize(ref buffer, size);
    }

    private readonly record struct BlockCopy(int WordStart, int PaletteStart, int Bits);

    private readonly record struct PaletteEntry(BlockStateId State, MaterialId Material);

    private readonly record struct ObjectCell(int Index, int Entity);
}
