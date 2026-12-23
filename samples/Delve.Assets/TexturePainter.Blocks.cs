using System;

namespace Delve.Assets;

/// <summary>Deterministic painters for every atlas layer. This file holds the dispatcher and block textures.</summary>
internal static partial class TexturePainter
{
    private static readonly uint[] Grass = { Canvas.C(88, 140, 52), Canvas.C(102, 156, 58), Canvas.C(74, 124, 46), Canvas.C(112, 166, 66) };
    private static readonly uint[] Dirt = { Canvas.C(122, 84, 52), Canvas.C(136, 96, 60), Canvas.C(108, 72, 44), Canvas.C(146, 106, 68) };
    private static readonly uint[] Sand = { Canvas.C(226, 202, 140), Canvas.C(216, 190, 128), Canvas.C(234, 212, 152), Canvas.C(208, 182, 120) };
    private static readonly uint[] Gravel = { Canvas.C(128, 122, 116), Canvas.C(150, 142, 134), Canvas.C(104, 98, 94), Canvas.C(166, 158, 148) };
    private static readonly uint[] Sandstone = { Canvas.C(214, 170, 108), Canvas.C(200, 150, 92), Canvas.C(226, 186, 124), Canvas.C(184, 136, 84) };
    private static readonly uint[] Limestone = { Canvas.C(222, 216, 196), Canvas.C(232, 226, 208), Canvas.C(210, 204, 184) };
    private static readonly uint[] Slate = { Canvas.C(66, 74, 92), Canvas.C(78, 88, 108), Canvas.C(56, 62, 78), Canvas.C(88, 98, 118) };
    private static readonly uint[] Basalt = { Canvas.C(46, 44, 50), Canvas.C(56, 54, 62), Canvas.C(38, 36, 42) };
    private static readonly uint[] Host = { Canvas.C(112, 108, 104), Canvas.C(124, 120, 114), Canvas.C(100, 96, 94) };
    private static readonly uint[] Wood = { Canvas.C(172, 128, 72), Canvas.C(184, 140, 80), Canvas.C(160, 116, 64) };
    private static readonly uint[] Bark = { Canvas.C(92, 62, 36), Canvas.C(106, 72, 42), Canvas.C(78, 52, 30) };

    /// <summary>Paints the layer <paramref name="name"/> (e.g. "block/dirt") into a fresh canvas.</summary>
    public static byte[] Paint(string name)
    {
        var c = new Canvas(name);
        int slash = name.IndexOf('/');
        string group = name.Substring(0, slash);
        string key = name.Substring(slash + 1);
        bool known = group switch
        {
            "block" => PaintBlock(c, key),
            "item" => PaintItem(c, key),
            "mob" => PaintMob(c, key),
            "ui" => PaintUi(c, key),
            "fx" => PaintFx(c, key),
            _ => false,
        };
        if (!known)
        {
            throw new ArgumentException("No painter for layer " + name);
        }
        return c.Data;
    }

    private static bool PaintBlock(Canvas c, string key)
    {
        switch (key)
        {
            case "air": return true;
            case "grass_top": c.FillNoise(Grass, 1); Speck(c, Canvas.C(140, 190, 80), 12, 2); return true;
            case "grass_side":
                c.FillNoise(Dirt, 2);
                for (int x = 0; x < 16; x++)
                {
                    int depth = 3 + (c.Rand(x, 0, 3) & 1);
                    for (int y = 0; y < depth; y++) c.Set(x, y, Canvas.Pick(Grass, c.Rand(x, y, 4)));
                }
                return true;
            case "dirt": c.FillNoise(Dirt, 5); Speck(c, Canvas.C(90, 60, 38), 10, 6); Speck(c, Canvas.C(160, 150, 140), 5, 7); return true;
            case "sand": c.FillNoise(Sand, 8); return true;
            case "gravel": c.FillNoise(Gravel, 9, 2); Speck(c, Canvas.C(80, 76, 72), 14, 10); return true;
            case "sandstone_top": c.FillNoise(Sand, 11); Speck(c, Canvas.C(196, 160, 100), 22, 12); return true;
            case "sandstone_side": Bands(c, Sandstone, 3, 0, 13); return true;
            case "limestone": c.FillNoise(Limestone, 14); Fossils(c); return true;
            case "slate": Bands(c, Slate, 3, 5, 15); return true;
            case "basalt": BasaltTex(c); return true;
            case "bedrock": c.FillNoise(new[] { Canvas.C(30, 28, 32), Canvas.C(40, 38, 42), Canvas.C(22, 20, 24) }, 16, 2); Speck(c, Canvas.C(70, 66, 74), 14, 17); return true;
            case "coal_ore": Ore(c, new[] { Canvas.C(20, 20, 24), Canvas.C(34, 34, 40), Canvas.C(52, 52, 60) }, false); return true;
            case "copper_ore": Ore(c, new[] { Canvas.C(214, 120, 62), Canvas.C(232, 146, 80), Canvas.C(84, 168, 130) }, false); return true;
            case "iron_ore": Ore(c, new[] { Canvas.C(216, 176, 150), Canvas.C(200, 150, 130), Canvas.C(232, 200, 176) }, false); return true;
            case "ember_ore": Ore(c, new[] { Canvas.C(232, 70, 30), Canvas.C(255, 130, 40), Canvas.C(255, 200, 80) }, true); return true;
            case "log_top": LogTop(c); return true;
            case "log_side": for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) c.Set(x, y, Canvas.Pick(Bark, c.Rand(x, 0, 18) / 2 + c.Rand(x, y, 19) / 2)); return true;
            case "leaves": Leaves(c); return true;
            case "planks": PlankTex(c); return true;
            case "cobble": Cobble(c, Host); return true;
            case "workbench_top": PlankTex(c); GridLines(c); return true;
            case "workbench_side": PlankTex(c); Tools(c); return true;
            case "furnace_top": Cobble(c, new[] { Canvas.C(80, 78, 82), Canvas.C(92, 90, 94), Canvas.C(68, 66, 70) }); c.Rect(4, 4, 11, 11, Canvas.C(30, 28, 30)); c.Rect(5, 5, 10, 10, Canvas.C(48, 44, 44)); return true;
            case "furnace_side": Furnace(c); return true;
            case "water": c.FillNoise(new[] { Canvas.C(48, 100, 190), Canvas.C(56, 112, 204), Canvas.C(40, 88, 176) }, 20, 2, 170); return true;
            case "lava": c.FillNoise(new[] { Canvas.C(240, 100, 20), Canvas.C(255, 150, 30), Canvas.C(220, 70, 16), Canvas.C(255, 210, 70) }, 21, 2); return true;
            case "glass": Glass(c); return true;
            case "ember_heart": EmberHeart(c); return true;
            default: return PaintPlant(c, key);
        }
    }

    private static void Speck(Canvas c, uint rgb, int count, int salt)
    {
        for (int i = 0; i < count; i++)
        {
            c.Set(c.Rand(i, 0, salt + 100) & 15, c.Rand(i, 1, salt + 100) & 15, rgb);
        }
    }

    private static void Bands(Canvas c, uint[] pal, int bandHeight, int slant, int salt)
    {
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                int band = (y + (slant == 0 ? 0 : x / slant)) / bandHeight;
                int edge = (y + (slant == 0 ? 0 : x / slant)) % bandHeight == 0 ? 1 : 0;
                int pick = (int)((c.Seed >> 5) + (ulong)band * 7UL) & 0x3;
                if (edge == 1 && (c.Rand(x, y, salt) & 1) == 0) pick++;
                if ((c.Rand(x, y, salt + 1) & 15) == 0) pick += 2;
                c.Set(x, y, pal[pick % pal.Length]);
            }
        }
    }

    private static void Fossils(Canvas c)
    {
        uint f = Canvas.C(176, 168, 148);
        for (int i = 0; i < 3; i++)
        {
            int x = 1 + c.Rand(i, 0, 30) % 12, y = 1 + c.Rand(i, 1, 30) % 13;
            c.Set(x, y, f);
            c.Set(x + 1, y, f);
            c.Set(x + 1, y + 1, Canvas.Shade(f, -24));
        }
    }

    private static void BasaltTex(Canvas c)
    {
        c.FillNoise(Basalt, 40);
        for (int y = 0; y < 16; y++)
        {
            int off = ((y / 4) & 1) * 4;
            for (int x = 0; x < 16; x++)
            {
                if (y % 4 == 0 || (x + off) % 8 == 0) c.Set(x, y, Canvas.Shade(c.Rgb(x, y), -14));
                else if ((y % 4 == 1 || (x + off) % 8 == 1) && (c.Rand(x, y, 41) & 3) == 0) c.Set(x, y, Canvas.C(76, 74, 86));
            }
        }
    }

    private static void Ore(Canvas c, uint[] orePal, bool glow)
    {
        c.FillNoise(Host, 50);
        for (int k = 0; k < 5; k++)
        {
            int cx = 2 + c.Rand(k, 0, 51) % 11, cy = 2 + c.Rand(k, 1, 51) % 11;
            for (int dy = 0; dy < 2; dy++)
            {
                for (int dx = 0; dx < 2; dx++)
                {
                    if (dx + dy < 2 || (c.Rand(k, dx + dy * 2, 52) & 1) == 0) c.Set(cx + dx, cy + dy, Canvas.Pick(orePal, c.Rand(cx + dx, cy + dy, 53)));
                }
            }
            if ((c.Rand(k, 5, 54) & 1) == 0) c.Set(cx - 1, cy, orePal[0]);
            if (glow) c.Set(cx, cy, Canvas.C(255, 236, 140));
        }
    }

    private static void LogTop(Canvas c)
    {
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                double dx = x - 7.5, dy = y - 7.5;
                int ring = (int)Math.Sqrt(dx * dx + dy * dy);
                bool border = x < 2 || y < 2 || x > 13 || y > 13;
                uint col = border ? Canvas.Pick(Bark, c.Rand(x, y, 60)) : Wood[(ring & 1) == 0 ? 0 : 2];
                if (!border && ring == 0) col = Canvas.C(196, 150, 90);
                c.Set(x, y, col);
            }
        }
    }

    private static void Leaves(Canvas c)
    {
        uint[] pal = { Canvas.C(60, 118, 44), Canvas.C(72, 136, 50), Canvas.C(46, 98, 38), Canvas.C(88, 150, 58) };
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                int r = c.Rand(x, y, 61);
                if (r < 56) c.Set(x, y, 0, 0);
                else c.Set(x, y, Canvas.Pick(pal, c.Rand(x, y, 62)));
            }
        }
    }

    private static void PlankTex(Canvas c)
    {
        for (int y = 0; y < 16; y++)
        {
            int board = y / 4;
            for (int x = 0; x < 16; x++)
            {
                uint col = Wood[(board + c.Rand(x / 2, board, 63)) % 3];
                if (y % 4 == 3) col = Canvas.Shade(col, -34);
                else if ((c.Rand(x, y, 64) & 7) == 0) col = Canvas.Shade(col, -16);
                int joint = (board & 1) == 0 ? 5 : 12;
                if (x == joint && y % 4 != 3) col = Canvas.Shade(col, -30);
                c.Set(x, y, col);
            }
        }
    }

    private static void GridLines(Canvas c)
    {
        for (int i = 3; i < 16; i += 5)
        {
            c.Rect(i, 1, i, 14, Canvas.C(96, 64, 34));
            c.Rect(1, i, 14, i, Canvas.C(96, 64, 34));
        }
        c.Rect(0, 0, 15, 0, Canvas.C(110, 74, 40));
        c.Rect(0, 15, 15, 15, Canvas.C(110, 74, 40));
    }

    private static void Tools(Canvas c)
    {
        c.Rect(0, 0, 15, 2, Canvas.C(120, 82, 44));
        c.Rect(3, 6, 4, 13, Canvas.C(80, 56, 32));
        c.Rect(1, 5, 6, 6, Canvas.C(150, 150, 156));
        c.Line(10, 13, 13, 6, Canvas.C(80, 56, 32));
        c.Rect(11, 5, 14, 6, Canvas.C(170, 170, 176));
    }

    private static void Cobble(Canvas c, uint[] pal)
    {
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                int id = CellId(c, x, y);
                uint col = pal[(id * 5 + c.Rand(id, 0, 70)) % pal.Length];
                if (x < 15 && CellId(c, x + 1, y) != id || y < 15 && CellId(c, x, y + 1) != id) col = Canvas.Shade(col, -42);
                else if ((c.Rand(x, y, 71) & 7) == 0) col = Canvas.Shade(col, 14);
                c.Set(x, y, col);
            }
        }
    }

    private static int CellId(Canvas c, int x, int y)
    {
        int best = 0, bestD = int.MaxValue;
        for (int gy = 0; gy < 4; gy++)
        {
            for (int gx = 0; gx < 4; gx++)
            {
                int cx = gx * 4 + 2 + c.Rand(gx, gy, 72) % 3 - 1, cy = gy * 4 + 2 + c.Rand(gx, gy, 73) % 3 - 1;
                int d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                if (d < bestD) { bestD = d; best = gy * 4 + gx; }
            }
        }
        return best;
    }

    private static void Furnace(Canvas c)
    {
        Cobble(c, new[] { Canvas.C(96, 94, 98), Canvas.C(108, 106, 110), Canvas.C(84, 82, 86) });
        c.Rect(4, 5, 11, 12, Canvas.C(26, 24, 26));
        c.Rect(5, 6, 10, 11, Canvas.C(14, 12, 14));
        c.Rect(5, 11, 10, 11, Canvas.C(230, 110, 30));
        c.Rect(6, 10, 9, 10, Canvas.C(255, 170, 50));
        c.Rect(4, 13, 11, 13, Canvas.C(58, 56, 60));
    }

    private static void Glass(Canvas c)
    {
        uint frame = Canvas.C(196, 228, 240);
        for (int i = 0; i < 16; i++)
        {
            c.Set(i, 0, frame); c.Set(i, 15, frame); c.Set(0, i, frame); c.Set(15, i, frame);
        }
        c.Line(3, 6, 6, 3, Canvas.C(240, 252, 255));
        c.Line(3, 9, 9, 3, Canvas.C(220, 244, 252), 200);
    }

    private static void EmberHeart(Canvas c)
    {
        c.FillNoise(new[] { Canvas.C(48, 20, 22), Canvas.C(62, 26, 26), Canvas.C(38, 16, 18) }, 80);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                double d = Math.Abs(x - 7.5) + Math.Abs(y - 7.5);
                if (d <= 3) c.Set(x, y, Canvas.C(255, 214, 120));
                else if (d <= 5) c.Set(x, y, Canvas.C(255, 120, 40));
                else if (d <= 7) c.Set(x, y, ((x + y) & 1) == 0 ? Canvas.C(214, 48, 36) : Canvas.C(170, 30, 30));
                else if (d <= 8) c.Set(x, y, Canvas.C(110, 24, 26));
            }
        }
        c.Set(6, 6, Canvas.C(255, 250, 220));
    }
}
