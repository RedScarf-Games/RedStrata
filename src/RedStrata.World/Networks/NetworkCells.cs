using RedStrata.Core.Mathematics;

namespace RedStrata.World.Networks;

/// <summary>Cell packing, side geometry and shared limits for connected-block networks.</summary>
internal static class NetworkCells
{
    /// <summary>Number of distinct game-defined node kinds (kind byte must be below this).</summary>
    public const int KindCount = 16;

    /// <summary>Mask of the six connection sides (bit 0 = +X, 1 = -X, 2 = +Y, 3 = -Y, 4 = +Z, 5 = -Z).</summary>
    public const byte AllSides = 0x3F;

    /// <summary>Lowest coordinate accepted by <see cref="InRange"/>.</summary>
    public const int MinCoord = -(1 << 20);

    /// <summary>Highest coordinate accepted by <see cref="InRange"/>.</summary>
    public const int MaxCoord = (1 << 20) - 1;

    private const int CoordBits = 21;
    private const long CoordMask = (1L << CoordBits) - 1;

    private static readonly Int3[] Offsets =
    {
        new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1),
    };

    /// <summary>True when every coordinate of <paramref name="cell"/> fits the packed key range.</summary>
    public static bool InRange(Int3 cell) =>
        cell.X >= MinCoord && cell.X <= MaxCoord &&
        cell.Y >= MinCoord && cell.Y <= MaxCoord &&
        cell.Z >= MinCoord && cell.Z <= MaxCoord;

    /// <summary>Packs a cell into a non-negative key; key order is the ordering used for ids and node lists.</summary>
    public static long Pack(Int3 cell) =>
        ((long)cell.X & CoordMask) << (2 * CoordBits) |
        ((long)cell.Y & CoordMask) << CoordBits |
        ((long)cell.Z & CoordMask);

    /// <summary>Inverse of <see cref="Pack"/>.</summary>
    public static Int3 Unpack(long key) =>
        new(SignExtend((key >> (2 * CoordBits)) & CoordMask),
            SignExtend((key >> CoordBits) & CoordMask),
            SignExtend(key & CoordMask));

    /// <summary>Neighbour cell across <paramref name="side"/>.</summary>
    public static Int3 Step(Int3 cell, int side) => cell + Offsets[side];

    /// <summary>True when the edge between a node with <paramref name="mask"/> at side <paramref name="side"/> and its neighbour is open on both ends.</summary>
    public static bool Connects(byte mask, byte neighbourMask, int side) =>
        (mask & (1 << side)) != 0 && (neighbourMask & (1 << (side ^ 1))) != 0;

    private static int SignExtend(long field) =>
        field > MaxCoord ? (int)field - (1 << CoordBits) : (int)field;
}
