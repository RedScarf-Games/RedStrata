using RedStrata.Core.Determinism;

namespace Terraces.AssetGen;

/// <summary>The two textures with holes, as RGBA rows from the top.</summary>
internal static class Textures
{
    public const int Size = 32;

    /// <summary>Four pickets and two rails.</summary>
    public static byte[] Fence()
    {
        return Paint((x, y) =>
        {
            int across = x % 8;
            bool picket = across is >= 2 and < 6 && y >= (across is 2 or 5 ? 3 : 1); // Pointed at the top.
            bool rail = y is (>= 8 and < 11) or (>= 22 and < 25);
            if (!picket && !rail) return (0xC9A877, false);
            return (picket ? (across == 5 ? 0xB08D60 : 0xC9A877) : 0x9C7A50, true);
        });
    }

    /// <summary>Clumps of leaves in four greens. The holes are where no clump is.</summary>
    public static byte[] Leaves()
    {
        const int clumps = 90;
        int[] greens = [0x3F6B2C, 0x4E7E33, 0x5E8F3B, 0x72A147];
        return Paint((x, y) =>
        {
            for (int i = 0; i < clumps; i++) // The first one is on top.
            {
                ulong h = Hash64.Mix(77, i);
                int dx = Around(x - Hash64.Below(h, Size)), dy = Around(y - Hash64.Below(Hash64.Mix(h, 1), Size));
                if ((dx * dx) + (dy * dy) <= 5 + Hash64.Below(Hash64.Mix(h, 2), 4)) return (greens[Hash64.Below(Hash64.Mix(h, 3), 4)], true);
            }

            return (0x35591F, false);
        });

        static int Around(int d) => d > Size / 2 ? d - Size : d < -Size / 2 ? d + Size : d;
    }

    private static byte[] Paint(System.Func<int, int, (int Color, bool Solid)> pixel)
    {
        var rgba = new byte[Size * Size * 4];
        for (int i = 0; i < Size * Size; i++)
        {
            (int color, bool solid) = pixel(i % Size, i / Size);
            (rgba[i * 4], rgba[(i * 4) + 1], rgba[(i * 4) + 2], rgba[(i * 4) + 3]) =
                ((byte)(color >> 16), (byte)(color >> 8), (byte)color, solid ? (byte)255 : (byte)0);
        }

        return rgba;
    }
}
