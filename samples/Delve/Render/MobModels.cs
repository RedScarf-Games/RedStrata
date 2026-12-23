using System;
using System.Collections.Generic;
using Delve.Assets;
using Delve.Game;
using RedStrata.Render.GL;

namespace Delve.Render;

/// <summary>Cuboid models for each mob kind, plus walk-cycle pitch data.</summary>
internal sealed class MobModels
{
    private const float SwingAngle = 0.7f;

    private readonly CuboidModel[] _models = new CuboidModel[(int)MobKind.Count];
    private readonly int[][] _animParts = new int[(int)MobKind.Count][];
    private readonly float[][] _animSigns = new float[(int)MobKind.Count][];

    /// <summary>Builds all models from the atlas layer names.</summary>
    public MobModels()
    {
        BuildHare();
        BuildGrazer();
        BuildCrawler();
        BuildGloom();
        BuildImp();
    }

    /// <summary>Model for a mob kind.</summary>
    public CuboidModel Model(MobKind kind) => _models[(int)kind];

    /// <summary>Number of parts in a mob's model.</summary>
    public int PartCount(MobKind kind) => _models[(int)kind].PartCount;

    /// <summary>Fills per-part pitches (radians) for a walk phase. Parts not animated get zero.</summary>
    public void Pitches(MobKind kind, double walkPhase, Span<float> pitches)
    {
        pitches.Clear();
        int[] parts = _animParts[(int)kind];
        float[] signs = _animSigns[(int)kind];
        float swing = (float)Math.Sin(walkPhase) * SwingAngle;
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] < pitches.Length) pitches[parts[i]] = swing * signs[i];
        }
    }

    private void BuildHare()
    {
        Layers(MobKind.Hare, out ushort skin, out ushort face, out ushort accent);
        var p = new List<CuboidPart>();
        Box(p, 6, 5, 8, -3, 4, -4, Uniform(skin), -1);
        int head = p.Count;
        Box(p, 5, 5, 5, -2.5f, 6, 3, Head(skin, face), -1);
        Box(p, 1.5f, 5, 1, -2.5f, 11, 4, Uniform(accent), head);
        Box(p, 1.5f, 5, 1, 1, 11, 4, Uniform(accent), head);
        int[] legs = new int[4];
        legs[0] = Leg(p, -2.5f, 2, 1.5f, 2, 4, Uniform(skin));
        legs[1] = Leg(p, 0.5f, 2, 1.5f, 2, 4, Uniform(skin));
        legs[2] = Leg(p, -2.5f, 2, -3.5f, 2, 4, Uniform(skin));
        legs[3] = Leg(p, 0.5f, 2, -3.5f, 2, 4, Uniform(skin));
        Finish(MobKind.Hare, p, legs, Quadruped);
    }

    private void BuildGrazer()
    {
        Layers(MobKind.Grazer, out ushort skin, out ushort face, out ushort accent);
        var p = new List<CuboidPart>();
        Box(p, 10, 9, 16, -5, 10, -8, Uniform(skin), -1);
        Box(p, 8, 1, 10, -4, 19, -6, Uniform(accent), -1);
        int head = p.Count;
        Box(p, 7, 7, 7, -3.5f, 14, 7, Head(skin, face), -1);
        Box(p, 1, 3, 1, -4, 21, 9, Uniform(accent), head);
        Box(p, 1, 3, 1, 3, 21, 9, Uniform(accent), head);
        int[] legs = new int[4];
        legs[0] = Leg(p, -5, 3, 5, 3, 10, Uniform(skin));
        legs[1] = Leg(p, 2, 3, 5, 3, 10, Uniform(skin));
        legs[2] = Leg(p, -5, 3, -8, 3, 10, Uniform(skin));
        legs[3] = Leg(p, 2, 3, -8, 3, 10, Uniform(skin));
        Finish(MobKind.Grazer, p, legs, Quadruped);
    }

    private void BuildCrawler()
    {
        Layers(MobKind.Crawler, out ushort skin, out ushort face, out ushort accent);
        var p = new List<CuboidPart>();
        Box(p, 14, 5, 16, -7, 3, -8, Uniform(skin), -1);
        Box(p, 10, 1, 10, -5, 8, -5, Uniform(accent), -1);
        Box(p, 8, 5, 6, -4, 3, 8, Head(skin, face), -1);
        int[] legs = new int[6];
        float[] zs = { -7, -1, 5 };
        for (int i = 0; i < 3; i++)
        {
            legs[i * 2] = Leg(p, -9, 2, zs[i], 2, 3, Uniform(accent));
            legs[i * 2 + 1] = Leg(p, 7, 2, zs[i], 2, 3, Uniform(accent));
        }
        Finish(MobKind.Crawler, p, legs, Hexapod);
    }

    private void BuildGloom()
    {
        Layers(MobKind.Gloom, out ushort skin, out ushort face, out ushort accent);
        var p = new List<CuboidPart>();
        Box(p, 6, 12, 4, -3, 12, -2, Uniform(skin), -1);
        Box(p, 6, 6, 6, -3, 24, -3, Head(skin, face), -1);
        int[] limbs = new int[4];
        limbs[0] = Leg(p, -3, 3, -1.5f, 3, 12, Uniform(skin));
        limbs[1] = Leg(p, 0, 3, -1.5f, 3, 12, Uniform(skin));
        limbs[2] = Arm(p, -5, -1, 2, 12, 12, Uniform(accent));
        limbs[3] = Arm(p, 3, -1, 2, 12, 12, Uniform(accent));
        Finish(MobKind.Gloom, p, limbs, Biped);
    }

    private void BuildImp()
    {
        Layers(MobKind.EmberImp, out ushort skin, out ushort face, out ushort accent);
        var p = new List<CuboidPart>();
        Box(p, 6, 6, 4, -3, 5, -2, Uniform(skin), -1);
        int head = p.Count;
        Box(p, 6, 6, 6, -3, 11, -3, Head(skin, face), -1);
        Box(p, 1, 3, 1, -3, 17, -1, Uniform(accent), head);
        Box(p, 1, 3, 1, 2, 17, -1, Uniform(accent), head);
        int[] legs = new int[2];
        legs[0] = Leg(p, -2.5f, 2, -1, 2, 5, Uniform(skin));
        legs[1] = Leg(p, 0.5f, 2, -1, 2, 5, Uniform(skin));
        Finish(MobKind.EmberImp, p, legs, Biped);
    }

    // Gait sign patterns: diagonal pairs swing together.
    private static readonly float[] Quadruped = { 1, -1, -1, 1 };
    private static readonly float[] Hexapod = { 1, -1, -1, 1, 1, -1 };
    private static readonly float[] Biped = { 1, -1, -1, 1 };

    private void Finish(MobKind kind, List<CuboidPart> parts, int[] anim, float[] signs)
    {
        _models[(int)kind] = new CuboidModel(parts.ToArray());
        _animParts[(int)kind] = anim;
        float[] s = new float[anim.Length];
        for (int i = 0; i < s.Length; i++) s[i] = signs[i % signs.Length];
        _animSigns[(int)kind] = s;
    }

    private static void Layers(MobKind kind, out ushort skin, out ushort face, out ushort accent)
    {
        string name = kind == MobKind.EmberImp ? "ember_imp" : kind.ToString().ToLowerInvariant();
        skin = Layer("mob/" + name + "_skin");
        face = Layer("mob/" + name + "_face");
        accent = Layer("mob/" + name + "_accent");
    }

    private static ushort Layer(string name)
    {
        int i = DelveAtlas.IndexOf(name);
        return i < 0 ? (ushort)0 : (ushort)i;
    }

    private static CuboidFaceLayers Uniform(ushort l) => new(l, l, l, l, l, l);

    private static CuboidFaceLayers Head(ushort skin, ushort face) => new(skin, skin, skin, skin, face, skin);

    private static int Leg(List<CuboidPart> p, float x, float sx, float z, float sz, float height, CuboidFaceLayers faces)
    {
        // Leg stands on the ground; pivots at its top.
        int index = p.Count;
        p.Add(new CuboidPart(sx, height, sz, x + sx / 2, height, z + sz / 2, x, 0, z, faces, -1));
        return index;
    }

    private static int Arm(List<CuboidPart> p, float x, float z, float sx, float height, float top, CuboidFaceLayers faces)
    {
        // Arm hangs from shoulder height 'top' + 12 (body top); pivot at its top edge.
        int index = p.Count;
        float y = 24 - height;
        p.Add(new CuboidPart(sx, height, sx, x + sx / 2, y + height, z + sx / 2, x, y, z, faces, -1));
        return index;
    }

    private static void Box(List<CuboidPart> p, float sx, float sy, float sz, float ox, float oy, float oz,
        CuboidFaceLayers faces, int parent)
    {
        p.Add(new CuboidPart(sx, sy, sz, ox + sx / 2, oy + sy / 2, oz + sz / 2, ox, oy, oz, faces, parent));
    }
}
