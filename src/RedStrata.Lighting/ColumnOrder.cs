using System;

namespace RedStrata.Lighting;

/// <summary>Offsets of the columns around a focus, nearest first.</summary>
internal static class ColumnOrder
{
    /// <param name="Dx">Chunks along x.</param>
    /// <param name="Dz">Chunks along z.</param>
    /// <param name="Ring">Distance as the side of a square, like the radius of the streamer.</param>
    internal readonly record struct Offset(short Dx, short Dz, byte Ring);

    public static Offset[] Create(int radius)
    {
        int side = (2 * radius) + 1;
        var offsets = new Offset[side * side];
        var keys = new int[offsets.Length];
        int n = 0;
        for (int dz = -radius; dz <= radius; dz++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                offsets[n] = new Offset((short)dx, (short)dz, (byte)Math.Max(Math.Abs(dx), Math.Abs(dz)));
                keys[n++] = (dx * dx) + (dz * dz);
            }
        }

        Array.Sort(keys, offsets);
        return offsets;
    }
}
