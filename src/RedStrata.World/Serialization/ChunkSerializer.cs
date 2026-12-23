using System;
using System.Collections.Generic;
using System.Numerics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Serialization;

/// <summary>
/// Deterministic binary codec for one chunk's delta over the procedural base. The same bytes serve
/// disk persistence and network streaming.
/// Layout: u8 version, i32 chunkX, i32 chunkZ, u64 stamps[4] (per layer, in layer-bit order), vari32 lowest
/// section (its Y / 16), varu32 sectionCount, block sections, objects with a 64-bit number, column overlay (see
/// <see cref="Write"/>). Version 3 is version 2 with the fills behind it (<see cref="TerrainSpan.Fill"/>): varu32 count, then
/// for each varu32 number of the span in the chunk, as the difference to the one before (the first to -1), and u8 fill. A chunk
/// without fills is always version 2, so one chunk has one encoding. <see cref="ChunkUpgrade"/> reads version 1.
/// </summary>
public static partial class ChunkSerializer
{
    /// <summary>Version of a chunk whose cells are all full.</summary>
    public const byte FormatVersion = 2;

    /// <summary>Version of a chunk with partly filled cells.</summary>
    public const byte FillFormatVersion = 3;

    private const int Columns = ColumnOverlay.Columns;
    private const int Edge = WorldLayout.ChunkSize;
    private const int Volume = BlockSection.Volume;
    private const int LayerCount = 4;

    /// <summary>True when the snapshot holds no delta: no overlay, objects, non-air blocks, or stamps.</summary>
    public static bool IsEmpty(ChunkSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        for (int i = 0; i < LayerCount; i++)
        {
            if (snapshot.Stamp((ChunkLayers)(1 << i)) != 0) return false;
        }
        if (snapshot.Objects.Length != 0) return false;
        for (int c = 0; c < Columns; c++)
        {
            if (snapshot.HasOverlay(c) && snapshot.Spans(c).Length != 0) return false;
        }
        for (int s = 0; s < snapshot.SectionCount; s++)
        {
            if (HasBlocks(snapshot.RawSection(s))) return false;
        }
        return true;
    }

    /// <summary>
    /// Writes the snapshot's delta. Output is canonical: sections in ascending order with first-occurrence
    /// palettes, objects sorted by local key, overlay records in ascending column order. Sections without
    /// non-air blocks and columns without spans are omitted.
    /// </summary>
    /// <param name="snapshot">Chunk to write.</param>
    /// <param name="w">Receives the bytes.</param>
    /// <param name="ids">Numbers of a stored world. Null writes the ids themselves, for a peer with the same registry.</param>
    public static void Write(ChunkSnapshot snapshot, ByteWriter w, IdTranslation? ids = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(w);
        w.WriteU8(snapshot.HasFills ? FillFormatVersion : FormatVersion);
        w.WriteI32(snapshot.Pos.X);
        w.WriteI32(snapshot.Pos.Z);
        for (int i = 0; i < LayerCount; i++)
        {
            w.WriteU64(snapshot.Stamp((ChunkLayers)(1 << i)));
        }
        w.WriteVarI32(snapshot.LowestSection);
        w.WriteVarU32((uint)snapshot.SectionCount);
        WriteBlocks(snapshot, w, ids);
        WriteObjects(snapshot, w);
        WriteOverlay(snapshot, w, ids);
        if (snapshot.HasFills) WriteFills(snapshot, w);
    }

    private static bool HasBlocks(ReadOnlySpan<ushort> raw)
    {
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] != 0) return true;
        }
        return false;
    }

    /// <summary>Bits per palette index: 0 for a single entry, otherwise ceil(log2(count)).</summary>
    private static int PaletteBits(int paletteCount) =>
        paletteCount <= 1 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)(paletteCount - 1));

    private static void WriteBlocks(ChunkSnapshot snapshot, ByteWriter w, IdTranslation? ids)
    {
        int present = 0;
        for (int s = 0; s < snapshot.SectionCount; s++)
        {
            if (HasBlocks(snapshot.RawSection(s))) present++;
        }
        w.WriteVarU32((uint)present);

        var palette = new List<ushort>();
        var lookup = new Dictionary<ushort, int>();
        var indices = new int[Volume];
        for (int s = 0; s < snapshot.SectionCount; s++)
        {
            ReadOnlySpan<ushort> raw = snapshot.RawSection(s);
            if (!HasBlocks(raw)) continue;

            palette.Clear();
            lookup.Clear();
            for (int i = 0; i < Volume; i++)
            {
                ushort value = raw[i];
                if (!lookup.TryGetValue(value, out int index))
                {
                    index = palette.Count;
                    lookup.Add(value, index);
                    palette.Add(value);
                }
                indices[i] = index;
            }

            int bits = PaletteBits(palette.Count);
            w.WriteVarU32((uint)s);
            w.WriteU8((byte)bits);
            w.WriteVarU32((uint)palette.Count);
            for (int p = 0; p < palette.Count; p++)
            {
                w.WriteU16(ids is null ? palette[p] : ids.Store(new BlockStateId(palette[p])));
            }
            WritePacked(w, indices, bits);
        }
    }

    /// <summary>Packs indices LSB-first: index i occupies bits [i*bits, i*bits + bits).</summary>
    private static void WritePacked(ByteWriter w, int[] indices, int bits)
    {
        if (bits == 0) return;
        var buffer = new byte[(Volume * bits + 7) / 8];
        for (int i = 0; i < Volume; i++)
        {
            uint value = (uint)indices[i];
            long start = (long)i * bits;
            for (int b = 0; b < bits; b++)
            {
                if (((value >> b) & 1) != 0)
                {
                    long bit = start + b;
                    buffer[bit >> 3] |= (byte)(1 << (int)(bit & 7));
                }
            }
        }
        w.WriteBytes(buffer);
    }

    private static long ObjectKey(Int3 cell) =>
        ((long)cell.Y * Edge + WorldLayout.CellToLocal(cell.Z)) * Edge + WorldLayout.CellToLocal(cell.X);

    private static void WriteObjects(ChunkSnapshot snapshot, ByteWriter w)
    {
        (Int3 Cell, int Entity)[] objects = snapshot.Objects.ToArray();
        Array.Sort(objects, (a, b) => ObjectKey(a.Cell).CompareTo(ObjectKey(b.Cell)));
        w.WriteVarU32((uint)objects.Length);
        foreach ((Int3 cell, int entity) in objects)
        {
            w.WriteU8((byte)WorldLayout.CellToLocal(cell.X));
            w.WriteU8((byte)WorldLayout.CellToLocal(cell.Z));
            w.WriteI32(cell.Y);
            w.WriteI64(entity);
        }
    }

    private static void WriteFills(ChunkSnapshot snapshot, ByteWriter w)
    {
        int count = 0;
        for (int c = 0; c < Columns; c++)
        {
            foreach (byte fill in snapshot.Fills(c)) count += fill == 0 ? 0 : 1;
        }

        w.WriteVarU32((uint)count);
        int span = 0;
        int previous = -1;
        for (int c = 0; c < Columns; c++)
        {
            foreach (byte fill in snapshot.Fills(c))
            {
                if (fill != 0)
                {
                    w.WriteVarU32((uint)(span - previous));
                    w.WriteU8(fill);
                    previous = span;
                }

                span++;
            }
        }
    }

    private static void WriteOverlay(ChunkSnapshot snapshot, ByteWriter w, IdTranslation? ids)
    {
        int records = 0;
        for (int c = 0; c < Columns; c++)
        {
            if (snapshot.HasOverlay(c) && snapshot.Spans(c).Length != 0) records++;
        }
        w.WriteVarU32((uint)records);
        for (int c = 0; c < Columns; c++)
        {
            if (!snapshot.HasOverlay(c)) continue;
            ReadOnlySpan<ulong> spans = snapshot.Spans(c);
            if (spans.Length == 0) continue;

            w.WriteU8((byte)c);
            w.WriteVarU32((uint)spans.Length);
            foreach (ulong raw in spans)
            {
                var span = new TerrainSpan(raw);
                w.WriteI16((short)span.Bottom);
                w.WriteI16((short)span.Top);
                w.WriteU16(ids is null ? span.Material.Value : ids.Store(span.Material));
                w.WriteU16(ids is null ? span.Fluid.Value : ids.Store(span.Fluid));
            }
        }
    }
}
