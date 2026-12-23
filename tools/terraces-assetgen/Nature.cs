using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace Terraces.AssetGen;

/// <summary>What stands on the land in large numbers, so it has few triangles. The origin is on the ground.</summary>
internal static class Nature
{
    /// <summary>A trunk, and three crowns of leaves. The leaves are a texture with holes: a cutout material.</summary>
    public static GlbModel Tree()
    {
        var model = new GlbModel(Textures.Leaves(), Textures.Size);
        Part wood = model.Add("wood");
        Part leaves = model.Add("leaves", textured: true, cutout: true);
        const double r = 0.22, up = 2.2;
        wood.Block(0x6A4A30,
            [new(-r * 0.6, up, -r * 0.6), new(r * 0.6, up, -r * 0.6), new(r * 0.6, up, r * 0.6), new(-r * 0.6, up, r * 0.6)],
            [new(-r, -0.5, -r), new(r, -0.5, -r), new(r, -0.5, r), new(-r, -0.5, r)]);
        Ball(leaves, new Double3(0, 2.7, 0), new Double3(1.45, 1.15, 1.45), jitter: 0.12, seed: 1, _ => 0xDDE8D0);
        Ball(leaves, new Double3(0.55, 3.6, 0.25), new Double3(1.0, 0.9, 1.0), jitter: 0.12, seed: 2, _ => 0xEEF5DC);
        Ball(leaves, new Double3(-0.4, 3.9, -0.3), new Double3(0.85, 0.85, 0.85), jitter: 0.12, seed: 3, _ => 0xFFFFE8);
        return model;
    }

    public static GlbModel Stone()
    {
        var model = new GlbModel();
        Ball(model.Add("stone"), new Double3(0, 0.25, 0), new Double3(0.95, 0.65, 0.75), jitter: 0.22, seed: 9,
            face => 0x8C8A85 + (0x010101 * Hash64.Below(Hash64.Mix(5, face), 24)));
        return model;
    }

    /// <summary>A pile of rocks that is higher than the water over a spring gets, with a wet top.</summary>
    public static GlbModel Spring()
    {
        var model = new GlbModel();
        Part rock = model.Add("rock");
        Ball(rock, new Double3(0, 0.3, 0), new Double3(0.6, 0.6, 0.6), jitter: 0.2, seed: 3, Shade);
        Ball(rock, new Double3(0.08, 0.95, -0.05), new Double3(0.42, 0.5, 0.42), jitter: 0.2, seed: 4, Shade);
        Ball(rock, new Double3(0, 1.38, 0), new Double3(0.3, 0.16, 0.3), jitter: 0.1, seed: 5, _ => 0x5FB4DC);
        return model;

        static int Shade(int face) => 0x77787C + (0x010101 * Hash64.Below(Hash64.Mix(6, face), 24));
    }

    /// <summary>A grate over a hole in the ground, between four posts that show from far away.</summary>
    public static GlbModel Drain()
    {
        var model = new GlbModel();
        Part iron = model.Add("iron");
        iron.Box(0x15181C, -0.48, 0, -0.48, 0.48, 0.02, 0.48);
        foreach (double at in new[] { -0.3, -0.1, 0.1, 0.3 }) iron.Box(0x5A6068, at - 0.04, 0.02, -0.48, at + 0.04, 0.08, 0.48);
        foreach (double x in new[] { -0.43, 0.43 })
        {
            foreach (double z in new[] { -0.43, 0.43 }) iron.Box(0xC8783A, x - 0.06, 0, z - 0.06, x + 0.06, 1.3, z + 0.06);
        }

        return model;
    }

    /// <summary>A lumpy ball of twenty triangles. Each shows the lower half of the texture as one triangle.</summary>
    private static void Ball(Part part, Double3 middle, Double3 radius, double jitter, ulong seed, Func<int, int> color)
    {
        double g = (1 + Math.Sqrt(5)) / 2, length = Math.Sqrt(1 + (g * g));
        var points = new Double3[12];
        for (int i = 0; i < 12; i++)
        {
            Double3 p = Corner(i);
            double size = (1 + (jitter * Hash64.ToSigned(Hash64.Mix(seed, i)))) / length;
            points[i] = new Double3(p.X * radius.X, p.Y * radius.Y, p.Z * radius.Z) * size;
        }

        // The corners of a face of an icosahedron are neighbours: 2 apart before the jitter and the scale.
        int face = 0;
        for (int i = 0; i < 12; i++)
        {
            for (int k = i + 1; k < 12; k++)
            {
                for (int m = k + 1; m < 12; m++)
                {
                    if (!Near(i, k) || !Near(k, m) || !Near(i, m)) continue;
                    Double3 outward = points[i] + points[k] + points[m];
                    part.Face(color(face++), outward, [middle + points[i], middle + points[k], middle + points[m]],
                        [(0, 1), (1, 1), (0.5, 0)]);
                }
            }
        }

        bool Near(int i, int k) => Math.Abs((Corner(i) - Corner(k)).Length - 2) < 0.01;

        Double3 Corner(int i)
        {
            double a = (i & 1) == 0 ? 1 : -1, b = (i & 2) == 0 ? g : -g;
            return (i / 4) switch { 0 => new Double3(a, b, 0), 1 => new Double3(0, a, b), _ => new Double3(b, 0, a) };
        }
    }
}
