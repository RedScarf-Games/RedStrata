using System;

namespace Delve.Assets;

internal static partial class TexturePainter
{
    private readonly record struct MobLook(uint[] Skin, uint[] Accent, uint Eye, uint Pupil, bool Glow);

    private static MobLook LookOf(string kind) => kind switch
    {
        "hare" => new MobLook(new[] { Canvas.C(176, 134, 92), Canvas.C(190, 148, 104), Canvas.C(160, 120, 80) },
            new[] { Canvas.C(244, 236, 220), Canvas.C(228, 218, 200) }, Canvas.C(255, 255, 255), Canvas.C(30, 20, 20), false),
        "grazer" => new MobLook(new[] { Canvas.C(96, 134, 70), Canvas.C(108, 148, 78), Canvas.C(80, 116, 60) },
            new[] { Canvas.C(62, 90, 48), Canvas.C(196, 186, 140) }, Canvas.C(250, 250, 240), Canvas.C(24, 30, 20), false),
        "crawler" => new MobLook(new[] { Canvas.C(58, 36, 82), Canvas.C(68, 42, 96), Canvas.C(46, 28, 66) },
            new[] { Canvas.C(120, 70, 150), Canvas.C(30, 18, 44) }, Canvas.C(210, 240, 90), Canvas.C(20, 10, 30), false),
        "gloom" => new MobLook(new[] { Canvas.C(30, 38, 66), Canvas.C(38, 48, 82), Canvas.C(22, 28, 52) },
            new[] { Canvas.C(56, 72, 120), Canvas.C(20, 24, 44) }, Canvas.C(255, 250, 190), Canvas.C(255, 255, 255), true),
        _ => new MobLook(new[] { Canvas.C(196, 56, 36), Canvas.C(214, 72, 40), Canvas.C(170, 40, 30) },
            new[] { Canvas.C(255, 150, 40), Canvas.C(120, 24, 24) }, Canvas.C(255, 230, 100), Canvas.C(90, 10, 10), false),
    };

    private static bool PaintMob(Canvas c, string key)
    {
        int us = key.LastIndexOf('_');
        if (us <= 0)
        {
            return false;
        }
        string kind = key.Substring(0, us), part = key.Substring(us + 1);
        if (kind is not ("hare" or "grazer" or "crawler" or "gloom" or "ember_imp"))
        {
            return false;
        }
        MobLook look = LookOf(kind);
        switch (part)
        {
            case "skin": Skin(c, look); return true;
            case "face": Skin(c, look); Face(c, look, kind); return true;
            case "accent": Accent(c, look, kind); return true;
            default: return false;
        }
    }

    private static void Skin(Canvas c, MobLook look)
    {
        c.FillNoise(look.Skin, 120, 2);
        for (int i = 0; i < 18; i++)
        {
            int x = c.Rand(i, 0, 121) & 15, y = c.Rand(i, 1, 121) & 15;
            c.Set(x, y, Canvas.Shade(c.Rgb(x, y), -22));
        }
    }

    private static void Face(Canvas c, MobLook look, string kind)
    {
        if (look.Glow)
        {
            c.Rect(2, 5, 5, 8, Canvas.Shade(look.Skin[0], 24));
            c.Rect(10, 5, 13, 8, Canvas.Shade(look.Skin[0], 24));
        }
        c.Rect(3, 6, 4, 7, look.Eye);
        c.Rect(11, 6, 12, 7, look.Eye);
        c.Set(look.Glow ? 3 : 4, 7, look.Pupil);
        c.Set(look.Glow ? 12 : 11, 7, look.Pupil);
        uint dark = Canvas.Shade(look.Skin[2], -40);
        c.Rect(7, 9, 8, 10, kind == "hare" ? Canvas.C(236, 150, 160) : dark);
        c.Row(12, 6, 9, dark);
        if (kind == "crawler")
        {
            c.Rect(5, 12, 5, 13, look.Eye); c.Rect(10, 12, 10, 13, look.Eye);
        }
        if (kind == "ember_imp")
        {
            c.Rect(2, 2, 3, 3, look.Accent[0]); c.Rect(12, 2, 13, 3, look.Accent[0]);
        }
    }

    private static void Accent(Canvas c, MobLook look, string kind)
    {
        c.FillNoise(look.Accent, 130, kind == "gloom" ? 3 : 2);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                bool stripe = kind switch
                {
                    "ember_imp" => (x + y) % 5 == 0,
                    "crawler" => y % 4 == 0,
                    "grazer" => (x / 3 + y / 3) % 2 == 0 && c.Rand(x, y, 131) < 90,
                    "gloom" => (c.Rand(x, y, 132) & 15) == 0,
                    _ => y > 11 && (c.Rand(x, y, 133) & 3) == 0,
                };
                if (stripe) c.Set(x, y, Canvas.Shade(c.Rgb(x, y), kind == "gloom" ? 60 : -34));
            }
        }
    }
}
