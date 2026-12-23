using System;

namespace Delve.Assets;

internal static partial class TexturePainter
{
    private static readonly string[] HeartMask =
    {
        ".ooo...ooo.",
        "oRWRoooRRRo",
        "oRWRRRRRRRo",
        "oRRRRRRRRRo",
        "oRRRRRRRRRo",
        ".oRRRRRRRo.",
        "..oRRRRRo..",
        "...oRRRo...",
        "....oRo....",
        ".....o.....",
    };

    private static bool PaintUi(Canvas c, string key)
    {
        switch (key)
        {
            case "heart_full": Heart(c, 0); return true;
            case "heart_half": Heart(c, 1); return true;
            case "heart_empty": Heart(c, 2); return true;
            case "food_full": Drumstick(c, 0); return true;
            case "food_half": Drumstick(c, 1); return true;
            case "food_empty": Drumstick(c, 2); return true;
            case "bubble":
                c.Disc(8, 8, 5.5, Canvas.C(40, 90, 160), 120);
                c.Disc(8, 8, 4.5, Canvas.C(140, 200, 250), 150);
                c.Disc(8, 8, 3.5, Canvas.C(190, 228, 255), 110);
                c.Set(6, 6, Canvas.C(255, 255, 255)); c.Set(7, 5, Canvas.C(255, 255, 255));
                return true;
            case "slot":
                c.Fill(Canvas.C(70, 58, 50));
                c.Rect(2, 2, 13, 13, Canvas.C(48, 40, 36));
                c.Bevel(Canvas.C(30, 24, 22), Canvas.C(120, 104, 90), 2);
                return true;
            case "slot_selected":
                c.Fill(Canvas.C(70, 58, 50));
                c.Rect(3, 3, 12, 12, Canvas.C(48, 40, 36));
                c.Bevel(Canvas.C(255, 214, 96), Canvas.C(214, 150, 40), 3);
                c.Bevel(Canvas.C(255, 244, 190), Canvas.C(255, 244, 190), 1);
                return true;
            case "button": Button(c, Canvas.C(150, 120, 84), Canvas.C(180, 148, 106), Canvas.C(94, 70, 46)); return true;
            case "button_hover": Button(c, Canvas.C(176, 140, 96), Canvas.C(210, 176, 128), Canvas.C(110, 80, 50)); return true;
            case "panel":
                c.Fill(Canvas.C(58, 46, 38));
                c.Rect(4, 4, 11, 11, Canvas.C(72, 58, 48));
                for (int i = 0; i < 24; i++) c.Set(4 + c.Rand(i, 0, 110) % 8, 4 + c.Rand(i, 1, 110) % 8, Canvas.C(66, 52, 44));
                c.Bevel(Canvas.C(150, 120, 84), Canvas.C(26, 20, 18), 1);
                c.Rect(1, 1, 14, 1, Canvas.C(104, 82, 58)); c.Rect(1, 1, 1, 14, Canvas.C(104, 82, 58));
                c.Rect(2, 14, 14, 14, Canvas.C(36, 28, 24)); c.Rect(14, 2, 14, 14, Canvas.C(36, 28, 24));
                return true;
            case "arrow":
                c.Rect(2, 7, 9, 8, Canvas.C(240, 240, 240));
                for (int i = 0; i < 5; i++) c.Rect(9 + i, 4 + i, 9 + i, 11 - i, Canvas.C(240, 240, 240));
                c.Outline(Canvas.C(40, 40, 40));
                return true;
            case "flame":
                for (int y = 1; y < 15; y++)
                {
                    double w = y < 6 ? (y - 0.5) * 0.7 : y < 12 ? 3.8 : 3.8 - (y - 11) * 1.1;
                    int half = (int)w;
                    c.Row(y, 8 - half - (y < 6 ? 0 : 1), 7 + half + (y < 6 ? 0 : 1), y < 7 ? Canvas.C(255, 120, 30) : Canvas.C(235, 70, 24));
                    if (y > 7 && y < 14) c.Row(y, 8 - Math.Max(0, half - 2), 7 + Math.Max(0, half - 2), y > 10 ? Canvas.C(255, 236, 140) : Canvas.C(255, 190, 60));
                }
                c.Outline(Canvas.C(70, 24, 16));
                return true;
            case "sun":
                c.Rect(7, 0, 8, 2, Canvas.C(255, 200, 60)); c.Rect(7, 13, 8, 15, Canvas.C(255, 200, 60));
                c.Rect(0, 7, 2, 8, Canvas.C(255, 200, 60)); c.Rect(13, 7, 15, 8, Canvas.C(255, 200, 60));
                c.Set(2, 2, Canvas.C(255, 200, 60)); c.Set(13, 2, Canvas.C(255, 200, 60)); c.Set(2, 13, Canvas.C(255, 200, 60)); c.Set(13, 13, Canvas.C(255, 200, 60));
                c.Disc(8, 8, 4.8, Canvas.C(255, 214, 70)); c.Disc(7.5, 7.5, 3, Canvas.C(255, 244, 150));
                return true;
            case "moon":
                c.Disc(8, 8, 6, Canvas.C(226, 230, 244));
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double dx = x + 0.5 - 11, dy = y + 0.5 - 6.5;
                        if (dx * dx + dy * dy <= 25) c.Set(x, y, 0, 0);
                    }
                c.Set(4, 9, Canvas.C(170, 176, 200)); c.Set(5, 11, Canvas.C(170, 176, 200));
                return true;
            default: return false;
        }
    }

    private static void Heart(Canvas c, int mode)
    {
        for (int y = 0; y < HeartMask.Length; y++)
        {
            for (int x = 0; x < 11; x++)
            {
                char m = HeartMask[y][x];
                if (m == '.') continue;
                bool filled = mode == 0 || (mode == 1 && x <= 5);
                uint col = m == 'o' ? Canvas.C(60, 10, 16) : !filled ? Canvas.C(66, 40, 44) : m == 'W' ? Canvas.C(255, 160, 160) : Canvas.C(214, 30, 44);
                c.Set(x + 2, y + 3, col);
            }
        }
    }

    private static void Drumstick(Canvas c, int mode)
    {
        uint meat = Canvas.C(176, 92, 44), dim = Canvas.C(66, 48, 40), bone = Canvas.C(240, 232, 214);
        c.Line(9, 9, 13, 13, mode == 2 ? dim : bone);
        c.Set(13, 12, mode == 2 ? dim : bone); c.Set(12, 13, mode == 2 ? dim : bone);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                double dx = x + 0.5 - 7, dy = y + 0.5 - 6.5;
                if (dx * dx + dy * dy > 20) continue;
                bool filled = mode == 0 || (mode == 1 && x <= 6);
                c.Set(x, y, filled ? (dx + dy < -2 ? Canvas.C(222, 130, 70) : meat) : dim);
            }
        }
        c.Outline(Canvas.C(46, 24, 16));
    }

    private static void Button(Canvas c, uint fill, uint light, uint dark)
    {
        c.Fill(fill);
        c.Rect(4, 4, 11, 11, fill);
        c.Bevel(Canvas.C(30, 22, 16), Canvas.C(30, 22, 16), 1);
        c.Rect(1, 1, 14, 1, light); c.Rect(1, 1, 1, 14, light);
        c.Rect(2, 14, 14, 14, dark); c.Rect(14, 2, 14, 14, dark);
        c.Rect(2, 13, 13, 13, Canvas.Shade(dark, 20)); c.Rect(13, 2, 13, 13, Canvas.Shade(dark, 20));
    }

    private static bool PaintFx(Canvas c, string key)
    {
        if (!key.StartsWith("crack_", StringComparison.Ordinal) || key.Length != 7 || key[6] < '0' || key[6] > '9')
        {
            return false;
        }
        int stage = key[6] - '0';
        // Chain of crack segments; stage n shows the first 2*(n+1) of them.
        int[] segs =
        {
            8, 8, 6, 6, 6, 6, 5, 3, 8, 8, 10, 10, 10, 10, 12, 12,
            5, 3, 3, 2, 12, 12, 13, 15, 8, 8, 7, 11, 7, 11, 6, 14,
            6, 6, 3, 7, 10, 10, 14, 8, 3, 7, 1, 8, 14, 8, 15, 6,
            6, 14, 4, 15, 13, 15, 11, 14, 3, 2, 5, 0, 12, 12, 11, 12,
            2, 5, 0, 4, 15, 4, 12, 2, 4, 15, 2, 13, 9, 11, 9, 13,
        };
        int count = Math.Min(segs.Length / 4, 2 * (stage + 1));
        for (int i = 0; i < count; i++)
        {
            c.Line(segs[i * 4], segs[i * 4 + 1], segs[i * 4 + 2], segs[i * 4 + 3], Canvas.C(18, 14, 14), 210);
        }
        return true;
    }
}
