using System;
using System.Linq;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Platform.Win32.Native;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

public sealed class FontRasterizerTests : IDisposable
{
    private const string Family = "Segoe UI";
    private readonly Win32FontRasterizer _fonts = new Win32FontRasterizer();

    public void Dispose() => _fonts.Dispose();

    private int Open(float size = 16, bool bold = false, string family = Family)
    {
        Assert.True(_fonts.TryOpen(family, size, bold, out int font, out _), $"cannot open {family}");
        return font;
    }

    private long Ink(int font, int codePoint, out GlyphMetrics m)
    {
        Assert.True(_fonts.TryMeasure(font, codePoint, out m), $"U+{codePoint:X4} not measured");
        var alpha = new byte[m.Width * m.Height];
        Assert.True(_fonts.Rasterize(font, codePoint, alpha), $"U+{codePoint:X4} not rasterized");
        return alpha.Sum(a => (long)a);
    }

    [Test]
    public void FontMetricsAreSane()
    {
        foreach (int size in new[] { 9, 14, 16, 24, 48 })
        {
            Assert.True(_fonts.TryOpen(Family, size, false, out _, out FontMetrics m));
            Assert.InRange(m.Ascent, size * 0.8, size * 1.4);
            Assert.InRange(m.Descent, size * 0.1, size * 0.5);
            Assert.True(m.LineHeight >= m.Ascent + m.Descent);
        }
    }

    [Test]
    public void EveryLatinAndCyrillicLetterHasInkInsideTheLine()
    {
        foreach (bool bold in new[] { false, true })
        {
            Assert.True(_fonts.TryOpen(Family, 16, bold, out int font, out FontMetrics line));
            var letters = Enumerable.Range('!', '~' - '!' + 1).Concat(Enumerable.Range(0x410, 0x40)).Concat([0x401, 0x451]);
            foreach (int c in letters)
            {
                Assert.True(Ink(font, c, out GlyphMetrics m) > 0, $"U+{c:X4} is empty");
                Assert.InRange(m.Width, 1, 24, $"U+{c:X4} width");
                Assert.InRange(m.Advance, 2, 24, $"U+{c:X4} advance");
                Assert.InRange(m.BearingY, -line.Descent, line.Ascent + 1, $"U+{c:X4} top");
                Assert.InRange(m.Height - m.BearingY, -line.Ascent, line.Descent + 1, $"U+{c:X4} bottom");
            }
        }
    }

    [Test]
    public void CapitalSitsOnTheBaselineAndUsesFullCoverage()
    {
        int font = Open(32);
        Assert.True(_fonts.TryMeasure(font, 'H', out GlyphMetrics m));
        Assert.Near(m.Height, m.BearingY, 1);
        var alpha = new byte[m.Width * m.Height];
        Assert.True(_fonts.Rasterize(font, 'H', alpha));
        Assert.Equal(255, (int)alpha.Max());
    }

    [Test]
    public void BoldHasMoreInkAndLargerSizesAreLarger()
    {
        Assert.True(Ink(Open(20, true), 'Ж', out _) > Ink(Open(20), 'Ж', out GlyphMetrics small));
        Ink(Open(40), 'Ж', out GlyphMetrics large);
        Assert.InRange((double)large.Height / small.Height, 1.7, 2.3);
        Assert.InRange((double)large.Advance / small.Advance, 1.7, 2.3);
    }

    [Test]
    public void SpaceIsBlankWithAnAdvance()
    {
        int font = Open();
        Assert.Equal(0L, Ink(font, ' ', out GlyphMetrics m));
        Assert.Equal(0, m.Width);
        Assert.True(m.Advance > 0);
    }

    [Test]
    public void MissingGlyphsFallBack()
    {
        // Consolas has no CJK or replacement for astral characters; both must still draw something.
        int font = Open(16, false, "Consolas");
        Assert.True(Ink(font, 0x4E2D, out _) > 0);
        Assert.True(Ink(font, 0x1F600, out GlyphMetrics astral) > 0);
        Ink(font, 0xFFFD, out GlyphMetrics replacement);
        Assert.Equal(replacement, astral);
    }

    [Test]
    public void RejectsBadInput()
    {
        Assert.False(_fonts.TryOpen("RedStrata No Such Font", 16, false, out _, out _));
        Assert.False(_fonts.TryOpen("", 16, false, out _, out _));
        Assert.False(_fonts.TryOpen(new string('x', 200), 16, false, out _, out _));
        foreach (float size in new[] { 0f, -4f, float.NaN, float.PositiveInfinity, 1e9f })
        {
            Assert.False(_fonts.TryOpen(Family, size, false, out _, out _));
        }

        int font = Open();
        foreach (int c in new[] { -1, 0, '\n', 0x7F, 0x85, 0xD800, 0xDFFF, 0x110000 })
        {
            Assert.False(_fonts.TryMeasure(font, c, out _), $"{c:X}");
        }

        Assert.True(_fonts.TryMeasure(font, 'W', out GlyphMetrics m));
        Assert.False(_fonts.Rasterize(font, 'W', new byte[m.Width * m.Height - 1]));
        _fonts.Close(font);
        _fonts.Close(font);
        Assert.False(_fonts.TryMeasure(font, 'W', out _));
        Assert.False(_fonts.Rasterize(font, 'W', new byte[4096]));
    }

    /// <summary>Total coverage, in pixels, of the glyph's middle row divided by the number of vertical stems it crosses.</summary>
    private double StemWidth(int font, char c, int stems)
    {
        Assert.True(_fonts.TryMeasure(font, c, out GlyphMetrics m));
        var alpha = new byte[m.Width * m.Height];
        Assert.True(_fonts.Rasterize(font, c, alpha));
        return alpha.AsSpan(m.Height / 2 * m.Width, m.Width).ToArray().Sum(a => a / 255.0) / stems;
    }

    [Test]
    public void DigitsLettersAndCyrillicHaveEvenWeight()
    {
        (char Glyph, int Stems)[] letters = [('l', 1), ('I', 1), ('n', 2), ('u', 2)];
        (char Glyph, int Stems)[] others = [('1', 1), ('0', 2), ('П', 2), ('п', 2), ('Ш', 3), ('Ц', 2)];
        foreach (bool bold in new[] { false, true })
        {
            for (int size = 12; size <= 18; size++)
            {
                int font = Open(size, bold);
                double letter = letters.Average(x => StemWidth(font, x.Glyph, x.Stems));
                foreach ((char c, int stems) in others)
                {
                    Assert.InRange(StemWidth(font, c, stems) / letter, 0.85, 1.15, $"{c} at {size} px, bold {bold}");
                }
            }
        }
    }

    [Test]
    public void StemsStaySharpAtSmallSizes()
    {
        for (int size = 12; size <= 16; size++)
        {
            int font = Open(size);

            // The bar of T fills whole pixel rows, and the stems of these glyphs have a (nearly) solid pixel column.
            Assert.True(_fonts.TryMeasure(font, 'T', out GlyphMetrics m));
            var alpha = new byte[m.Width * m.Height];
            Assert.True(_fonts.Rasterize(font, 'T', alpha));
            Assert.True(alpha.Take(m.Width).Max() >= 240, $"bar of T at {size} px");
            foreach (char c in "1lIП")
            {
                Assert.True(_fonts.TryMeasure(font, c, out m));
                alpha = new byte[m.Width * m.Height];
                Assert.True(_fonts.Rasterize(font, c, alpha));
                Assert.True(alpha.Skip(m.Height / 2 * m.Width).Take(m.Width).Max() >= 220, $"stem of {c} at {size} px");
            }
        }
    }

    [Test]
    public void DigitsShareOneAdvance()
    {
        foreach (int size in new[] { 12, 13, 14, 15, 16, 21 })
        {
            int font = Open(size);
            Assert.Equal(1, "0123456789".Select(c => _fonts.TryMeasure(font, c, out GlyphMetrics m) ? m.Advance : -1).Distinct().Count());
        }
    }

    [Test]
    public void SamplesAreAveragedPerPixel()
    {
        // Two rows of 10 samples (stride 12) that start 3 samples into the first pixel.
        byte[] samples = [64, 64, 64, 64, 64, 64, 64, 64, 64, 64, 99, 99, 0, 0, 0, 0, 0, 32, 0, 0, 0, 0, 99, 99];
        var pixels = new byte[4];
        Win32FontRasterizer.AverageCoverage(samples, 10, 3, 2, 2, pixels);
        Assert.SequenceEqual(new byte[] { 159, 159, 0, 16 }, pixels);
    }

    [Test]
    public void AlignmentMovesAStraddlingStem()
    {
        byte[] stem = [64, 64, 64, 64, 64, 64, 64, 64];
        Assert.Equal(0, Win32FontRasterizer.AlignStems(stem, 8, 1, 8));
        Assert.Equal(4, Win32FontRasterizer.AlignStems(stem, 8, 1, 4));
        Assert.Equal(-2, Win32FontRasterizer.AlignStems(stem, 8, 1, -6));
        Assert.Equal(3, Win32FontRasterizer.AlignStems(stem, 8, 1, 5));
    }

    [Test]
    public void ReleasesEveryGdiHandle()
    {
        Cycle();
        uint before = GdiObjects();
        for (int i = 0; i < 100; i++)
        {
            Cycle();
        }

        Assert.InRange(GdiObjects(), 0, before + 5.0);

        static void Cycle()
        {
            using var fonts = new Win32FontRasterizer();
            Assert.True(fonts.TryOpen("Consolas", 16, false, out int closed, out _));
            Assert.True(fonts.TryOpen(Family, 16, true, out int left, out _));
            Assert.True(fonts.TryMeasure(closed, 0x4E2D, out _));
            Assert.True(fonts.TryMeasure(left, 0x1F600, out _));
            fonts.TryMeasure(closed, 'a', out _);
            fonts.Close(closed);
        }

        static uint GdiObjects() => User32.GetGuiResources(Kernel32.GetCurrentProcess(), 0);
    }
}
