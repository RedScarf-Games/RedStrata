using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Fluids;

/// <summary>Packed cell keys used by the fluid simulator. X and Z take 26 bits, Y takes 12 bits.</summary>
public static class FluidCells
{
    /// <summary>Packs a cell into a 64-bit key. Coordinates outside the range (x,z: +/-2^25, y: +/-2048) alias.</summary>
    public static long Key(Int3 cell) =>
        ((long)(cell.X & 0x3FFFFFF) << 38) | ((long)(cell.Y & 0xFFF) << 26) | (long)(cell.Z & 0x3FFFFFF);

    /// <summary>Unpacks a key produced by <see cref="Key"/>.</summary>
    public static Int3 Decode(long key)
    {
        int x = (int)(key >> 38);
        int y = ((int)((key >> 26) & 0xFFF) << 20) >> 20;
        int z = ((int)(key & 0x3FFFFFF) << 6) >> 6;
        return new Int3(x, y, z);
    }
}
