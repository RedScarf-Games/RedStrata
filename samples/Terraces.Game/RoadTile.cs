using System.Numerics;
using System.Runtime.CompilerServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World;

namespace Terraces;

/// <summary>
/// The roads of a quarter of a region. A server has no message for data of the game that belongs to the land, but it sends entities, so it
/// makes one for each quarter with a road. All roads of a region would not fit into a message.
/// </summary>
public struct RoadTile
{
    /// <summary>Columns along a side.</summary>
    public const int Side = 64;

    /// <summary>Its place, in tiles.</summary>
    public int X, Z;

    /// <summary>One bit for each column, along X.</summary>
    public RowBits Rows;

    [InlineArray(Side)]
    public struct RowBits
    {
        private ulong _row;
    }

    public readonly RegionPos Region => WorldLayout.RegionOfCell(X * Side, Z * Side);

    /// <summary>The middle, at height 0.</summary>
    public readonly Double3 Position => new((X + 0.5) * Side, 0, (Z + 0.5) * Side);

    /// <summary>Place of a row in the bits of its region, see <see cref="Roads.Of"/>.</summary>
    public readonly int WordOf(int row) => (((Z & 1) * Side) + row) * 2 + (X & 1);

    public readonly bool IsEmpty
    {
        get
        {
            foreach (ulong row in Rows)
            {
                if (row != 0) return false;
            }

            return true;
        }
    }

    /// <summary>Copies the roads of a tile.</summary>
    public static RoadTile Of(Roads roads, int x, int z)
    {
        var tile = new RoadTile { X = x, Z = z };
        var bits = roads.Of(tile.Region);
        for (int row = 0; row < Side && !bits.IsEmpty; row++) tile.Rows[row] = bits[tile.WordOf(row)];
        return tile;
    }

    /// <summary>Writes the rows that have a road.</summary>
    public static void Write(in RoadTile tile, ByteWriter output)
    {
        ulong used = 0;
        for (int row = 0; row < Side; row++) used |= tile.Rows[row] != 0 ? 1UL << row : 0;
        output.WriteI32(tile.X);
        output.WriteI32(tile.Z);
        output.WriteU64(used);
        for (; used != 0; used &= used - 1) output.WriteU64(tile.Rows[BitOperations.TrailingZeroCount(used)]);
    }

    public static RoadTile Read(ref ByteReader input, ushort version)
    {
        var tile = new RoadTile { X = input.ReadI32(), Z = input.ReadI32() };
        for (ulong used = input.ReadU64(); used != 0; used &= used - 1) tile.Rows[BitOperations.TrailingZeroCount(used)] = input.ReadU64();
        return tile;
    }
}
