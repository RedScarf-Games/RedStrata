using RedStrata.Core.Mathematics;

namespace Terraces.AssetGen;

/// <summary>
/// The buildings. The origin is in the middle of the footprint at the height of the ground, and the front looks to +Z. The sizes of the
/// footprints are in Terraces.Game/Building.cs. The solid boxes are what bodies and the pointer hit; the one of the floor covers the whole
/// footprint, so the boxes also tell where there is no place for another building.
/// </summary>
internal static class Buildings
{
    private const int Stone = 0x9A958C, Wood = 0x6E4B30, Plank = 0xA27B4F, Glass = 0x9FC6D8;

    /// <summary>7 x 5 m.</summary>
    public static GlbModel House()
    {
        var model = new GlbModel();
        Part paint = model.Add("paint");
        const double x = 3, z = 2, top = 2.9;
        paint.Box(Stone, -3.5, 0, -2.5, 3.5, 0.12, 2.5);
        Gable(paint, wall: 0xEADFC4, roof: 0xB5533A, x, z, top, ridge: 4.9, eaves: 0.45);

        // Timber: corners, and a beam along the front and the back.
        foreach (double side in new[] { -1.0, 1.0 })
        {
            foreach (double end in new[] { -1.0, 1.0 }) Post(paint, Wood, end * x, side * z, 0.12, top, 0.16);
            paint.Box(Wood, -x, 1.45, (side * z) - 0.05, x, 1.6, (side * z) + 0.05);
        }

        paint.Box(Wood, -0.55, 0.12, z, 0.55, 2.15, z + 0.08);
        paint.Box(Plank, -0.42, 0.12, z, 0.42, 2.02, z + 0.12);
        foreach (double at in new[] { -1.8, 1.8 }) Window(paint, at, z);
        paint.Box(Stone, 1.5, 3.2, -1.3, 2.2, 5.5, -0.6);
        model.Solid("floor", -3.5, -0.5, -2.5, 3.5, 0.12, 2.5);
        model.Solid("walls", -3, 0.12, -2, 3, 2.9, 2);
        model.Solid("roof", -3.4, 2.9, -1.6, 3.4, 3.9, 1.6);
        model.Solid("ridge", -3.4, 3.9, -0.7, 3.4, 5, 0.7);
        return model;
    }

    /// <summary>9 x 6 m.</summary>
    public static GlbModel Barn()
    {
        var model = new GlbModel();
        Part paint = model.Add("paint");
        const double x = 4.1, z = 2.6, top = 3.4;
        paint.Box(Stone, -4.5, 0, -3, 4.5, 0.12, 3);
        Gable(paint, wall: 0x9C4A3A, roof: 0x5B5F66, x, z, top, ridge: 5.7, eaves: 0.35);
        foreach (double at in new[] { -4.1, -2.0, 2.0, 4.1 })
        {
            Post(paint, 0xE8E0D0, at, z, 0.12, top, 0.14);
            Post(paint, 0xE8E0D0, at, -z, 0.12, top, 0.14);
        }

        // The door: two wings with a cross on each.
        paint.Box(0xE8E0D0, -1.5, 0.12, z, 1.5, 2.9, z + 0.06);
        foreach (double wing in new[] { -1.4, 0.05 })
        {
            const double w = 1.35, y0 = 0.2, y1 = 2.8, front = z + 0.1, t = 0.12;
            paint.Box(0x7E3A2D, wing, y0, z, wing + w, y1, front);
            paint.Face(0xE8E0D0, new Double3(0, 0, 1),
                [new(wing, y0, front + 0.01), new(wing + t, y0, front + 0.01), new(wing + w, y1, front + 0.01), new(wing + w - t, y1, front + 0.01)]);
            paint.Face(0xE8E0D0, new Double3(0, 0, 1),
                [new(wing, y1, front + 0.02), new(wing + t, y1, front + 0.02), new(wing + w, y0, front + 0.02), new(wing + w - t, y0, front + 0.02)]);
        }

        model.Solid("floor", -4.5, -0.5, -3, 4.5, 0.12, 3);
        model.Solid("walls", -4.1, 0.12, -2.6, 4.1, 3.4, 2.6);
        model.Solid("roof", -4.4, 3.4, -2, 4.4, 4.6, 2);
        model.Solid("ridge", -4.4, 4.6, -1, 4.4, 5.8, 1);
        return model;
    }

    /// <summary>4 x 3 m. The cloth is a single sheet, so its material has two sides.</summary>
    public static GlbModel Stall()
    {
        var model = new GlbModel();
        Part paint = model.Add("paint");
        Part cloth = model.Add("cloth", doubleSided: true);
        paint.Box(Plank, -2, 0, -1.5, 2, 0.1, 1.5);
        foreach (double x in new[] { -1.8, 1.8 })
        {
            Post(paint, Wood, x, -1.3, 0.1, 2.75, 0.12);
            Post(paint, Wood, x, 1.2, 0.1, 2.1, 0.12);
        }

        paint.Box(Wood, -1.7, 0.1, 0.55, 1.7, 0.95, 1.1);
        paint.Box(Plank, -1.8, 0.95, 0.45, 1.8, 1.05, 1.2);
        int[] goods = [0xC8452E, 0xE3A12F, 0x6E9A3C, 0xB56FA0];
        for (int i = 0; i < goods.Length; i++)
        {
            double x = -1.5 + (i * 0.8);
            paint.Box(Wood, x, 1.05, 0.55, x + 0.62, 1.2, 1.1);
            paint.Box(goods[i], x + 0.05, 1.2, 0.6, x + 0.57, 1.3, 1.05);
        }

        const int stripes = 10;
        for (int i = 0; i < stripes; i++)
        {
            double x0 = -2 + (i * 4.0 / stripes), x1 = x0 + (4.0 / stripes);
            int color = i % 2 == 0 ? 0xC23B32 : 0xF3EBDD;
            cloth.Face(color, new Double3(0, 1, 0), [new(x0, 2.8, -1.5), new(x1, 2.8, -1.5), new(x1, 2.1, 1.35), new(x0, 2.1, 1.35)]);
            cloth.Face(color, new Double3(0, 0, 1), [new(x0, 2.1, 1.35), new(x1, 2.1, 1.35), new((x0 + x1) / 2, 1.8, 1.45)]);
        }

        model.Solid("floor", -2, -0.5, -1.5, 2, 0.1, 1.5);
        model.Solid("table", -1.8, 0.1, 0.45, 1.8, 1.3, 1.2);
        model.Solid("cloth", -2, 2.1, -1.5, 2, 2.8, 1.35);
        return model;
    }

    /// <summary>5 x 4 m. The fence is a texture with holes on single sheets: a cutout material with two sides.</summary>
    public static GlbModel Garden()
    {
        var model = new GlbModel(Textures.Fence(), Textures.Size);
        Part paint = model.Add("paint");
        Part fence = model.Add("fence", textured: true, cutout: true, doubleSided: true);
        paint.Box(0x6F5138, -2.5, 0, -2, 2.5, 0.08, 2);
        for (int row = 0; row < 4; row++)
        {
            double z = -1.35 + (row * 0.9);
            paint.Box(0x5C412C, -2.2, 0.08, z - 0.25, 2.2, 0.2, z + 0.25);
            for (int i = 0; i < 9; i++)
            {
                double x = -1.95 + (i * 0.49), h = 0.28 + (((i * 7) + (row * 3)) % 4 * 0.06);
                paint.Box(row % 2 == 0 ? 0x5F9A3E : 0x86A83F, x - 0.13, 0.2, z - 0.13, x + 0.13, 0.2 + h, z + 0.13);
                if (row == 1) paint.Box(0xD9772B, x - 0.07, 0.2 + h, z - 0.07, x + 0.07, 0.3 + h, z + 0.07);
            }
        }

        // The gate is a gap in the front.
        Sheet(-2.4, -1.9, 2.4, -1.9);
        Sheet(-2.4, -1.9, -2.4, 1.9);
        Sheet(2.4, -1.9, 2.4, 1.9);
        Sheet(-2.4, 1.9, -0.6, 1.9);
        Sheet(0.6, 1.9, 2.4, 1.9);
        model.Solid("floor", -2.5, -0.5, -2, 2.5, 0.08, 2);
        model.Solid("back", -2.4, 0.08, -1.95, 2.4, 1.08, -1.85);
        model.Solid("left", -2.45, 0.08, -1.9, -2.35, 1.08, 1.9);
        model.Solid("right", 2.35, 0.08, -1.9, 2.45, 1.08, 1.9);
        model.Solid("front left", -2.4, 0.08, 1.85, -0.6, 1.08, 1.95);
        model.Solid("front right", 0.6, 0.08, 1.85, 2.4, 1.08, 1.95);
        return model;

        void Sheet(double x0, double z0, double x1, double z1)
        {
            double pickets = ((x1 - x0) + (z1 - z0)) / 1.2; // One repeat of the texture for 1.2 m, whole pickets at the ends.
            fence.Face(0xFFFFFF, new Double3(z1 - z0, 0, x1 - x0), [new(x0, 0.08, z0), new(x1, 0.08, z1), new(x1, 1.08, z1), new(x0, 1.08, z0)],
                [(0, 1), (pickets, 1), (pickets, 0), (0, 0)]);
        }
    }

    /// <summary>Walls with a roof that has its ridge along X.</summary>
    private static void Gable(Part paint, int wall, int roof, double x, double z, double top, double ridge, double eaves)
    {
        const double thick = 0.18;
        paint.Box(wall, -x, 0.12, -z, x, top, z);
        double slope = (ridge - top) / z, low = top - (slope * eaves), wide = z + eaves, end = x + eaves;
        foreach (double side in new[] { -1.0, 1.0 })
        {
            paint.Face(wall, new Double3(side, 0, 0), [new(side * x, top, -z), new(side * x, top, z), new(side * x, ridge, 0)]);
            paint.Block(roof,
                [new(-end, ridge + thick, 0), new(end, ridge + thick, 0), new(end, low + thick, side * wide), new(-end, low + thick, side * wide)],
                [new(-end, ridge, 0), new(end, ridge, 0), new(end, low, side * wide), new(-end, low, side * wide)]);
        }
    }

    private static void Window(Part paint, double x, double z)
    {
        paint.Box(Wood, x - 0.5, 1.05, z, x + 0.5, 2.15, z + 0.07);
        paint.Box(Glass, x - 0.4, 1.15, z, x - 0.04, 2.05, z + 0.1);
        paint.Box(Glass, x + 0.04, 1.15, z, x + 0.4, 2.05, z + 0.1);
    }

    private static void Post(Part paint, int color, double x, double z, double y0, double y1, double width) =>
        paint.Box(color, x - (width / 2), y0, z - (width / 2), x + (width / 2), y1, z + (width / 2));
}
