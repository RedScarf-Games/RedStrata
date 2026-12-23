using System;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

/// <summary>One drawn glyph.</summary>
internal readonly record struct Drawn(GlyphMetrics Metrics, byte[] Pixels)
{
    public int At(int x, int y) => Pixels[(y * Metrics.Width) + x];

    public double Ink
    {
        get
        {
            long sum = 0;
            foreach (byte b in Pixels)
            {
                sum += b;
            }

            return sum / 255.0;
        }
    }

    public static bool TryDraw(IFontRasterizer fonts, int font, int codePoint, out Drawn drawn)
    {
        drawn = default;
        if (!fonts.TryMeasure(font, codePoint, out GlyphMetrics m))
        {
            return false;
        }

        var pixels = new byte[m.Width * m.Height];
        if (!fonts.Rasterize(font, codePoint, pixels))
        {
            return false;
        }

        drawn = new Drawn(m, pixels);
        return true;
    }

    public static Drawn Draw(byte[] file, int codePoint, float size = 100, int face = 0)
    {
        using var set = new FontSet();
        set.Add("f", FontFile.Load(file, face));
        Assert.True(set.TryOpen("f", size, false, out int font, out _));
        Assert.True(TryDraw(set, font, codePoint, out Drawn drawn), $"glyph U+{codePoint:X} was not drawn");
        return drawn;
    }
}
