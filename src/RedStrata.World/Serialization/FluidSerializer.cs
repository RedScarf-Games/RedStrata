using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World.Fluids;
using RedStrata.World.Voxels;

namespace RedStrata.World.Serialization;

/// <summary>Stored state of one cell of a fluid rule. Level 0 with air: an empty cell that was waiting to be looked at.</summary>
public readonly record struct StoredFluid(Int3 Cell, MaterialId Material, int Level, bool Waiting);

/// <summary>
/// The fluid levels of one region, which the chunks do not hold.
/// Layout (version 1): vari32 lowest section, varu32 chunks (ascending X, then Z): i32 x, i32 z, varu32 fluids (ascending
/// number): u16 material, varu32 cells: varu32 distance to the previous position, u8 level 0 to 8 with bit 7 for "waiting". A
/// position is (y above the lowest section) * 256 + local z * 16 + local x.
/// </summary>
public static class FluidSerializer
{
    /// <summary>Current layout.</summary>
    public const ushort FormatVersion = 1;

    private const int MaxChunks = WorldLayout.RegionChunks * WorldLayout.RegionChunks;
    private const int WaitingBit = 0x80;

    /// <summary>
    /// The levels of a region, or null when it has none. An entry is left out when its cell holds something else by now.
    /// </summary>
    public static byte[]? Write(RegionPos region, IFluidRule fluids, VoxelWorld world, IdTranslation? ids = null)
    {
        ArgumentNullException.ThrowIfNull(fluids);
        ArgumentNullException.ThrowIfNull(world);
        return Encode(Capture(region, fluids, world), world.Layout.MinY, ids);
    }

    /// <summary>What <see cref="Encode"/> needs, copied on the thread that owns the world.</summary>
    internal static List<StoredFluid> Capture(RegionPos region, IFluidRule fluids, VoxelWorld world)
    {
        var cells = new List<StoredFluid>();
        fluids.CopyRegion(region, cells);
        cells.RemoveAll(c => c.Level > 0 ? world.Cell(c.Cell).Fluid != c.Material : !world.Layout.ContainsY(c.Cell.Y));
        return cells;
    }

    /// <summary>Writes the captured cells, which it sorts, on any thread. Null when there are none.</summary>
    internal static byte[]? Encode(List<StoredFluid> cells, int minY, IdTranslation? ids)
    {
        if (cells.Count == 0) return null;
        cells.Sort((a, b) =>
        {
            ChunkPos ca = WorldLayout.ChunkOf(a.Cell), cb = WorldLayout.ChunkOf(b.Cell);
            if (ca.X != cb.X) return ca.X.CompareTo(cb.X);
            if (ca.Z != cb.Z) return ca.Z.CompareTo(cb.Z);
            int byMaterial = Number(a).CompareTo(Number(b));
            return byMaterial != 0 ? byMaterial : Position(a.Cell, minY).CompareTo(Position(b.Cell, minY));
        });

        using var w = new ByteWriter(cells.Count * 2 + 64);
        w.WriteVarI32(minY / WorldLayout.SectionHeight);
        w.WriteVarU32((uint)Groups(0, cells.Count, c => WorldLayout.ChunkOf(c.Cell).Key));
        for (int chunk = 0; chunk < cells.Count;)
        {
            ChunkPos pos = WorldLayout.ChunkOf(cells[chunk].Cell);
            int chunkEnd = End(chunk, cells.Count, c => WorldLayout.ChunkOf(c.Cell).Key);
            w.WriteI32(pos.X);
            w.WriteI32(pos.Z);
            w.WriteVarU32((uint)Groups(chunk, chunkEnd, c => Number(c)));
            while (chunk < chunkEnd)
            {
                int end = End(chunk, chunkEnd, c => Number(c));
                w.WriteU16(Number(cells[chunk]));
                w.WriteVarU32((uint)(end - chunk));
                int last = 0;
                for (; chunk < end; chunk++)
                {
                    int position = Position(cells[chunk].Cell, minY);
                    w.WriteVarU32((uint)(position - last));
                    w.WriteU8((byte)(cells[chunk].Level | (cells[chunk].Waiting ? WaitingBit : 0)));
                    last = position;
                }
            }
        }

        return w.ToArray();

        ushort Number(StoredFluid c) => ids is null ? c.Material.Value : ids.Store(c.Material);

        int End(int from, int to, Func<StoredFluid, long> group)
        {
            int end = from + 1;
            while (end < to && group(cells[end]) == group(cells[from])) end++;
            return end;
        }

        int Groups(int from, int to, Func<StoredFluid, long> group)
        {
            int count = 0;
            for (; from < to; from = End(from, to, group)) count++;
            return count;
        }
    }

    /// <summary>Reads what <see cref="Write"/> wrote. Changes nothing.</summary>
    /// <exception cref="WireFormatException">The bytes are malformed or do not fit the region or the world.</exception>
    public static List<StoredFluid> Read(ReadOnlySpan<byte> data, RegionPos region, VoxelWorld world, IdTranslation? ids = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        var result = new List<StoredFluid>();
        var r = new ByteReader(data);
        long minY = (long)r.ReadVarI32() * WorldLayout.SectionHeight;
        int chunks = r.ReadCount(MaxChunks);
        ChunkPos previous = default;
        for (int i = 0; i < chunks; i++)
        {
            var chunk = new ChunkPos(r.ReadI32(), r.ReadI32());
            if (WorldLayout.RegionOfChunk(chunk) != region) throw new WireFormatException("fluid chunk outside of its region");
            if (i > 0 && (chunk.X < previous.X || (chunk.X == previous.X && chunk.Z <= previous.Z))) throw new WireFormatException("fluid chunks out of order");
            previous = chunk;
            int fluids = r.ReadCount(MaterialRegistry.MaxMaterials);
            int lastNumber = -1;
            for (int f = 0; f < fluids; f++)
            {
                ushort number = r.ReadU16();
                MaterialId material = new(number);
                if (number <= lastNumber || (ids is null ? !world.Materials.Contains(material) : !ids.TryMaterial(number, out material)))
                {
                    throw new WireFormatException("fluid out of order or not in the palette");
                }

                lastNumber = number;
                int cells = r.ReadCount(WorldLayout.ChunkColumns * WorldLayout.MaxHeight);
                long position = 0;
                for (int c = 0; c < cells; c++)
                {
                    uint distance = r.ReadVarU32();
                    byte state = r.ReadU8();
                    int level = state & ~WaitingBit;
                    bool waiting = (state & WaitingBit) != 0;
                    position += distance;
                    long y = minY + (position / WorldLayout.ChunkColumns);
                    if ((c > 0 && distance == 0) || y < world.Layout.MinY || y >= world.Layout.MaxY)
                    {
                        throw new WireFormatException("fluid cell out of order or outside of the world");
                    }

                    if (material.IsAir ? level != 0 || !waiting : level is < 1 or > FluidLevelMap.SourceLevel)
                    {
                        throw new WireFormatException("fluid level out of range");
                    }

                    int local = (int)(position % WorldLayout.ChunkColumns);
                    var cell = new Int3((chunk.X * WorldLayout.ChunkSize) + (local & 15), (int)y, (chunk.Z * WorldLayout.ChunkSize) + (local >> 4));
                    result.Add(new StoredFluid(cell, material, level, waiting));
                }
            }
        }

        r.ExpectEnd();
        return result;
    }

    private static int Position(Int3 cell, int minY) => ((cell.Y - minY) * WorldLayout.ChunkColumns) + ((cell.Z & 15) << 4) + (cell.X & 15);
}
