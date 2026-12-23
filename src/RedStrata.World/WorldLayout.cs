using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World;

/// <summary>
/// Immutable world dimensions. Chunks are 16 by 16 columns spanning the full height, sections are 16 cells tall,
/// regions are 8 by 8 chunks. Vertical bounds are half-open: cells with MinY &lt;= y &lt; MaxY exist.
/// </summary>
public readonly struct WorldLayout : IEquatable<WorldLayout>
{
    public const int ChunkSize = 16;
    public const int SectionHeight = 16;
    public const int RegionChunks = 8;
    public const int RegionCells = ChunkSize * RegionChunks;
    public const int ChunkColumns = ChunkSize * ChunkSize;
    /// <summary>Largest height in cells; overlay span offsets are 16-bit.</summary>
    public const int MaxHeight = 65535;

    public WorldLayout(int minY, int maxY)
    {
        if (minY % SectionHeight != 0 || maxY % SectionHeight != 0)
            throw new ArgumentException("MinY and MaxY must be multiples of the section height.");
        if (maxY <= minY) throw new ArgumentException("MaxY must be greater than MinY.");
        if ((long)maxY - minY > MaxHeight) throw new ArgumentException("World height exceeds " + MaxHeight + " cells.");
        // Single place where the layout is checked against the 16-bit TerrainSpan fields:
        // bottom is stored biased from TerrainSpan.MinY, top is stored biased up to TerrainSpan.MaxTop.
        if (minY < TerrainSpan.MinY || maxY > TerrainSpan.MaxTop)
            throw new ArgumentException("Layout [" + minY + ", " + maxY + ") does not fit TerrainSpan 16-bit range ["
                + TerrainSpan.MinY + ", " + TerrainSpan.MaxTop + "].");
        MinY = minY;
        MaxY = maxY;
    }

    /// <summary>Standard vertical layout: Y from -64 (inclusive) to 192 (exclusive).</summary>
    public static WorldLayout Standard => new(-64, 192);

    public int MinY { get; }
    public int MaxY { get; }
    public int Height => MaxY - MinY;
    public int SectionCount => Height / SectionHeight;

    public bool ContainsY(int y) => y >= MinY && y < MaxY;

    public static int CellToChunkCoord(int c) => MathX.FloorDiv(c, ChunkSize);
    public static int CellToLocal(int c) => MathX.FloorMod(c, ChunkSize);
    public static int ChunkToRegionCoord(int cc) => MathX.FloorDiv(cc, RegionChunks);
    public static int ChunkToLocalRegion(int cc) => MathX.FloorMod(cc, RegionChunks);

    public static ChunkPos ChunkOf(int x, int z) => new(CellToChunkCoord(x), CellToChunkCoord(z));
    public static ChunkPos ChunkOf(Int3 cell) => ChunkOf(cell.X, cell.Z);
    public static RegionPos RegionOfChunk(ChunkPos chunk) =>
        new(ChunkToRegionCoord(chunk.X), ChunkToRegionCoord(chunk.Z));
    public static RegionPos RegionOfCell(int x, int z) => RegionOfChunk(ChunkOf(x, z));

    /// <summary>Index of the section containing height y. The caller must check ContainsY first.</summary>
    public int SectionIndex(int y) => (y - MinY) / SectionHeight;

    /// <summary>Column index inside a chunk for local coordinates (0 to 15 each).</summary>
    public static int ColumnIndex(int localX, int localZ) => localZ * ChunkSize + localX;

    public bool Equals(WorldLayout other) => MinY == other.MinY && MaxY == other.MaxY;
    public override bool Equals(object? obj) => obj is WorldLayout other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(MinY, MaxY);
    public static bool operator ==(WorldLayout a, WorldLayout b) => a.Equals(b);
    public static bool operator !=(WorldLayout a, WorldLayout b) => !a.Equals(b);
    public override string ToString() => "WorldLayout[" + MinY + ".." + MaxY + ")";
}
