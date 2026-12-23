using System;
using System.Numerics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Serialization;

public static partial class ChunkSerializer
{
    /// <summary>
    /// Reads one chunk delta written by <see cref="Write"/> and replaces the target chunk's delta via
    /// <see cref="VoxelWorld"/> chunk installation. Throws <see cref="WireFormatException"/> for any malformed input.
    /// The caller decides whether trailing bytes are an error.
    /// </summary>
    /// <param name="r">Reader at the chunk.</param>
    /// <param name="target">World that receives the chunk.</param>
    /// <param name="expected">Position the chunk must have.</param>
    /// <param name="ids">The translation used by <see cref="Write"/>, or null when it was null there.</param>
    public static void Read(ref ByteReader r, VoxelWorld target, ChunkPos expected, IdTranslation? ids = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        WorldLayout layout = target.Layout;

        byte version = r.ReadU8();
        if (version != FormatVersion && version != FillFormatVersion)
        {
            throw new WireFormatException($"unsupported chunk format version {version}");
        }
        int x = r.ReadI32();
        int z = r.ReadI32();
        if (x != expected.X || z != expected.Z)
        {
            throw new WireFormatException("chunk position does not match expected position");
        }
        var chunk = new ChunkData(expected, layout.SectionCount);
        for (int i = 0; i < LayerCount; i++)
        {
            chunk.Stamps[i] = r.ReadU64();
        }
        int lowestSection = r.ReadVarI32();
        uint sectionCount = r.ReadVarU32();
        if (lowestSection != layout.MinY / WorldLayout.SectionHeight || sectionCount != (uint)layout.SectionCount)
        {
            throw new WireFormatException("sections do not match the world layout");
        }

        ReadBlocks(ref r, target, chunk, ids);
        ReadObjects(ref r, target, chunk);
        ReadOverlay(ref r, target, chunk, ids);
        if (version == FillFormatVersion) ReadFills(ref r, chunk);
        target.InstallChunk(chunk);
    }

    private static void ReadBlocks(ref ByteReader r, VoxelWorld target, ChunkData chunk, IdTranslation? ids)
    {
        int sectionCount = chunk.Sections.Length;
        int blockStates = target.Materials.BlockStateCount;
        int present = r.ReadCount(sectionCount);
        int maxPalette = Math.Min(Volume, blockStates);
        var palette = new ushort[maxPalette];
        long previous = -1;

        for (int p = 0; p < present; p++)
        {
            uint section = r.ReadVarU32();
            if (section >= (uint)sectionCount || section <= previous)
            {
                throw new WireFormatException("block section index out of range or not ascending");
            }
            previous = section;

            int bits = r.ReadU8();
            int paletteCount = r.ReadCount(maxPalette);
            if (paletteCount == 0)
            {
                throw new WireFormatException("empty block palette");
            }
            for (int i = 0; i < paletteCount; i++)
            {
                ushort value = r.ReadU16();
                BlockStateId id = new(value);
                if (ids is null ? value >= blockStates : !ids.TryBlock(value, out id))
                {
                    throw new WireFormatException("palette block state out of range");
                }
                palette[i] = id.Value;
            }
            if (paletteCount == 1 && palette[0] == 0)
            {
                throw new WireFormatException("block section contains only air");
            }
            if (bits != PaletteBits(paletteCount))
            {
                throw new WireFormatException("palette bit width mismatch");
            }

            ReadOnlySpan<byte> packed = r.ReadBytes((Volume * bits + 7) / 8);
            var sectionData = new BlockSection();
            int nonAir = 0;
            for (int i = 0; i < Volume; i++)
            {
                int index = UnpackIndex(packed, i, bits);
                if (index >= paletteCount)
                {
                    throw new WireFormatException("palette index out of range");
                }
                ushort value = palette[index];
                if (value != 0)
                {
                    sectionData.Set(i, new BlockStateId(value));
                    nonAir++;
                }
            }
            if (nonAir > 0)
            {
                chunk.Sections[(int)section] = sectionData;
            }
        }
    }

    private static int UnpackIndex(ReadOnlySpan<byte> packed, int i, int bits)
    {
        if (bits == 0) return 0;
        long start = (long)i * bits;
        int value = 0;
        for (int b = 0; b < bits; b++)
        {
            long bit = start + b;
            if ((((packed[(int)(bit >> 3)] >> (int)(bit & 7))) & 1) != 0)
            {
                value |= 1 << b;
            }
        }
        return value;
    }

    private static void ReadObjects(ref ByteReader r, VoxelWorld target, ChunkData chunk)
    {
        WorldLayout layout = target.Layout;
        int count = r.ReadCount(Columns * layout.Height);
        long previousKey = long.MinValue;
        for (int i = 0; i < count; i++)
        {
            int lx = r.ReadU8();
            int lz = r.ReadU8();
            int y = r.ReadI32();
            long number = r.ReadI64();
            if (lx >= Edge || lz >= Edge)
            {
                throw new WireFormatException("object local coordinate out of range");
            }
            if (!layout.ContainsY(y))
            {
                throw new WireFormatException("object height out of range");
            }
            if (number is 0 or < int.MinValue or > int.MaxValue)
            {
                throw new WireFormatException("object number is zero or does not fit 32 bits");
            }
            int entity = (int)number;
            long key = ((long)y * Edge + lz) * Edge + lx;
            if (key <= previousKey)
            {
                throw new WireFormatException("objects not in ascending order or duplicated");
            }
            previousKey = key;

            chunk.Objects ??= new CellIndex();
            int worldX = chunk.Pos.X * Edge + lx;
            int worldZ = chunk.Pos.Z * Edge + lz;
            if (!chunk.Objects.Add(worldX, y, worldZ, entity))
            {
                throw new WireFormatException("duplicate object cell");
            }
        }
    }

    private static void ReadFills(ref ByteReader r, ChunkData chunk)
    {
        ColumnOverlay? overlay = chunk.Overlay;
        int spans = 0;
        for (int c = 0; overlay is not null && c < Columns; c++) spans += overlay.GetSpans(c).Length;
        int count = r.ReadCount(spans);
        if (count == 0) throw new WireFormatException("a chunk without fills must not say that it has some");

        long index = -1;
        int column = 0;
        int before = 0; // spans in the columns before this one
        for (int i = 0; i < count; i++)
        {
            uint step = r.ReadVarU32();
            index += step;
            if (step == 0 || index >= spans) throw new WireFormatException("fill of a span out of range or not ascending");
            while (index - before >= overlay!.GetSpans(column).Length) before += overlay.GetSpans(column++).Length;
            byte fill = r.ReadU8();
            if (!overlay.TrySetFill(column, (int)index - before, fill)) throw new WireFormatException("fill of a full or covered cell");
        }
    }

    private static void ReadOverlay(ref ByteReader r, VoxelWorld target, ChunkData chunk, IdTranslation? ids)
    {
        WorldLayout layout = target.Layout;
        MaterialRegistry materials = target.Materials;
        int records = r.ReadCount(Columns);
        int previous = -1;
        var spans = new TerrainSpan[layout.Height];
        for (int n = 0; n < records; n++)
        {
            int column = r.ReadU8();
            if (column >= Columns || column <= previous)
            {
                throw new WireFormatException("overlay column out of range or not ascending");
            }
            previous = column;

            int spanCount = r.ReadCount(layout.Height);
            if (spanCount == 0)
            {
                throw new WireFormatException("overlay record has no spans");
            }
            for (int k = 0; k < spanCount; k++)
            {
                int bottom = r.ReadI16();
                int top = r.ReadI16();
                ushort material = r.ReadU16();
                ushort fluid = r.ReadU16();
                if (bottom >= top || bottom < layout.MinY || top > layout.MaxY)
                {
                    throw new WireFormatException("overlay span out of range");
                }
                var materialId = new MaterialId(material);
                var fluidId = new MaterialId(fluid);
                if (ids is null
                    ? !materials.Contains(materialId) || !materials.Contains(fluidId)
                    : !ids.TryMaterial(material, out materialId) || !ids.TryMaterial(fluid, out fluidId))
                {
                    throw new WireFormatException("overlay material out of range");
                }
                spans[k] = TerrainSpan.Make(bottom, top, materialId, fluidId);
            }

            chunk.Overlay ??= new ColumnOverlay();
            try
            {
                chunk.Overlay.SetSpans(column, spans.AsSpan(0, spanCount));
            }
            catch (ArgumentException ex)
            {
                throw new WireFormatException("overlay spans invalid: " + ex.Message);
            }
        }
    }
}
