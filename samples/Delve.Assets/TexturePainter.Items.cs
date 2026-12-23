using System;

namespace Delve.Assets;

internal static partial class TexturePainter
{
    private static readonly string[] TierNames = { "wood", "stone", "copper", "iron", "ember" };
    private static readonly uint[] TierMain =
    {
        Canvas.C(166, 118, 62), Canvas.C(128, 128, 134), Canvas.C(214, 122, 62), Canvas.C(214, 218, 228), Canvas.C(226, 62, 44),
    };
    private static readonly uint Outline = Canvas.C(34, 24, 24);
    private static readonly uint HandleCol = Canvas.C(120, 80, 42);

    private static bool PaintPlant(Canvas c, string key)
    {
        switch (key)
        {
            case "torch": Torch(c); return true;
            case "berry_bush":
                for (int y = 4; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++)
                    {
                        double dx = (x - 7.5) / 7.5, dy = (y - 11.0) / 7.0;
                        if (dx * dx + dy * dy <= 1.0 && c.Rand(x, y, 90) > 40)
                            c.Set(x, y, Canvas.Pick(new[] { Canvas.C(54, 110, 42), Canvas.C(70, 130, 50), Canvas.C(42, 92, 36) }, c.Rand(x, y, 91)));
                    }
                }
                for (int i = 0; i < 6; i++)
                {
                    int x = 3 + c.Rand(i, 0, 92) % 10, y = 7 + c.Rand(i, 1, 92) % 7;
                    if (c.Alpha(x, y) > 0) c.Set(x, y, Canvas.C(200, 30, 60));
                }
                return true;
            case "red_mushroom": Mushroom(c, Canvas.C(206, 44, 40), Canvas.C(246, 240, 226), true); return true;
            case "glow_mushroom": Mushroom(c, Canvas.C(40, 200, 220), Canvas.C(190, 255, 255), true); return true;
            default: return false;
        }
    }

    private static void Torch(Canvas c)
    {
        c.Rect(7, 7, 8, 15, HandleCol);
        c.Rect(8, 7, 8, 15, Canvas.Shade(HandleCol, -26));
        c.Rect(7, 4, 8, 6, Canvas.C(255, 170, 40));
        c.Rect(7, 5, 8, 5, Canvas.C(255, 230, 110));
        c.Set(7, 3, Canvas.C(255, 120, 30));
        c.Set(8, 2, Canvas.C(230, 90, 30));
    }

    private static void Mushroom(Canvas c, uint cap, uint dot, bool stem)
    {
        if (stem) c.Rect(7, 9, 8, 14, Canvas.C(236, 226, 200));
        c.Rect(7, 9, 7, 14, Canvas.C(246, 238, 216));
        for (int y = 4; y < 10; y++)
        {
            int half = y == 4 ? 3 : y == 5 ? 4 : 5;
            c.Row(y, 8 - half, 7 + half, cap);
        }
        c.Row(9, 3, 12, Canvas.Shade(cap, -40));
        c.Set(5, 6, dot); c.Set(9, 5, dot); c.Set(10, 7, dot); c.Set(7, 7, dot);
    }

    private static bool PaintItem(Canvas c, string key)
    {
        for (int t = 0; t < TierNames.Length; t++)
        {
            string prefix = TierNames[t] + "_";
            string rest = key.StartsWith(prefix, StringComparison.Ordinal) ? key.Substring(prefix.Length) : "";
            if (rest is "pickaxe" or "axe" or "shovel" or "sword")
            {
                Tool(c, rest, t);
                c.Outline(Outline);
                return true;
            }
        }
        if (key == "drop_shadow")
        {
            c.Disc(8, 8, 6, Canvas.C(0, 0, 0), 90);
            return true;
        }
        switch (key)
        {
            case "stick": c.Line(3, 12, 12, 3, HandleCol); c.Line(4, 12, 12, 4, Canvas.Shade(HandleCol, -24)); break;
            case "coal":
                c.Disc(8, 8.5, 5, Canvas.C(28, 28, 34)); c.Disc(7, 7.5, 3, Canvas.C(48, 48, 58));
                c.Set(6, 6, Canvas.C(110, 110, 124)); c.Set(10, 10, Canvas.C(18, 18, 22)); break;
            case "raw_copper": Nuggets(c, Canvas.C(212, 120, 60), Canvas.C(88, 170, 132)); break;
            case "raw_iron": Nuggets(c, Canvas.C(208, 168, 144), Canvas.C(140, 106, 90)); break;
            case "copper_ingot": Ingot(c, Canvas.C(222, 130, 66), Canvas.C(250, 180, 110), Canvas.C(160, 84, 40)); break;
            case "iron_ingot": Ingot(c, Canvas.C(206, 210, 220), Canvas.C(244, 246, 252), Canvas.C(140, 146, 160)); break;
            case "ember_crystal":
                for (int y = 0; y < 16; y++)
                    for (int x = 0; x < 16; x++)
                    {
                        double d = Math.Abs(x - 7.5) / 3.5 + Math.Abs(y - 8.0) / 6.5;
                        if (d <= 1.0) c.Set(x, y, x < 8 ? Canvas.C(255, 120, 50) : Canvas.C(206, 40, 36));
                    }
                c.Line(7, 4, 7, 10, Canvas.C(255, 224, 150)); c.Set(6, 7, Canvas.C(255, 190, 110)); break;
            case "berries":
                c.Disc(5.5, 10.5, 2.5, Canvas.C(196, 28, 64)); c.Disc(10.5, 9.5, 2.5, Canvas.C(214, 40, 76)); c.Disc(8, 6.5, 2.5, Canvas.C(180, 24, 70));
                c.Set(5, 9, Canvas.C(255, 160, 180)); c.Set(10, 8, Canvas.C(255, 160, 180)); c.Rect(7, 2, 9, 3, Canvas.C(60, 140, 50)); break;
            case "mushroom": Mushroom(c, Canvas.C(206, 44, 40), Canvas.C(246, 240, 226), true); break;
            case "roast_mushroom": Mushroom(c, Canvas.C(140, 80, 40), Canvas.C(196, 140, 80), true); c.Rect(7, 9, 8, 14, Canvas.C(190, 150, 100)); break;
            case "raw_meat": Meat(c, Canvas.C(214, 90, 100), Canvas.C(246, 150, 156)); break;
            case "cooked_meat": Meat(c, Canvas.C(150, 84, 44), Canvas.C(196, 124, 66)); break;
            case "torch": Torch(c); break;
            default: return false;
        }
        c.Outline(Outline);
        return true;
    }

    private static void Meat(Canvas c, uint main, uint light)
    {
        c.Line(11, 11, 14, 14, Canvas.C(240, 234, 220));
        c.Disc(7, 7.5, 5, main);
        c.Disc(6, 6.5, 2.5, light);
        c.Line(9, 10, 12, 13, Canvas.C(240, 234, 220));
        c.Set(14, 13, Canvas.C(240, 234, 220));
    }

    private static void Nuggets(Canvas c, uint main, uint accent)
    {
        c.Disc(6, 9.5, 3.5, main); c.Disc(10.5, 7.5, 3, Canvas.Shade(main, -22)); c.Disc(9, 11.5, 2.5, Canvas.Shade(main, 14));
        c.Set(5, 8, accent); c.Set(10, 6, accent); c.Set(9, 11, accent); c.Set(7, 10, Canvas.Shade(main, 40));
    }

    private static void Ingot(Canvas c, uint main, uint light, uint dark)
    {
        for (int y = 5; y <= 11; y++)
        {
            int shift = (11 - y) / 2;
            c.Row(y, 2 + shift, 11 + shift, y <= 6 ? light : y >= 10 ? dark : main);
        }
        c.Row(6, 3, 12, light);
    }

    private static void Tool(Canvas c, string kind, int tier)
    {
        uint head = TierMain[tier], light = Canvas.Shade(head, 36), dark = Canvas.Shade(head, -40);
        uint handle = tier == 0 ? Canvas.Shade(HandleCol, -20) : HandleCol;
        switch (kind)
        {
            case "pickaxe":
                c.Line(2, 13, 12, 3, handle);
                c.Line(7, 5, 9, 3, dark); c.Line(9, 3, 13, 3, dark); c.Line(13, 3, 14, 4, dark); c.Line(14, 4, 15, 7, dark);
                c.Line(7, 4, 9, 2, head); c.Line(9, 2, 13, 2, light); c.Line(13, 2, 14, 3, head); c.Line(14, 3, 15, 6, head);
                break;
            case "axe":
                c.Line(2, 13, 12, 3, handle);
                c.Row(1, 11, 13, light); c.Row(2, 10, 14, head); c.Row(3, 10, 15, head); c.Row(4, 11, 15, head); c.Row(5, 12, 15, dark); c.Row(6, 13, 14, dark);
                c.Set(12, 3, handle);
                break;
            case "shovel":
                c.Line(2, 13, 11, 4, handle);
                c.Row(0, 13, 14, light); c.Row(1, 12, 15, head); c.Row(2, 12, 15, head); c.Row(3, 12, 14, dark);
                c.Set(11, 4, handle); c.Set(12, 4, handle);
                break;
            default:
                c.Line(4, 11, 14, 1, head); c.Line(5, 11, 14, 2, dark); c.Line(4, 10, 13, 1, light);
                c.Line(2, 9, 6, 13, tier == 0 ? Canvas.Shade(HandleCol, -40) : Canvas.C(150, 150, 156));
                c.Line(1, 14, 3, 12, handle); c.Set(1, 14, Canvas.Shade(handle, 30));
                break;
        }
    }
}
