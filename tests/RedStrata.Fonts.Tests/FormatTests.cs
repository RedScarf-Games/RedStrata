using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

/// <summary>Placement, scale, limits and the less common operators and table forms.</summary>
public sealed class FormatTests
{
    [Test]
    public void TheLeftSideBearingPlacesATrueTypeOutline()
    {
        Assert.Equal(10f, Drawn.Draw(SyntheticFonts.TrueType(), 'A').Metrics.BearingX);
        foreach (int metricsCount in new[] { 1, 3 })
        {
            // A full 'hmtx' entry and one that holds the bearing only.
            Drawn moved = Drawn.Draw(SyntheticFonts.TrueType(squareShift: 50, metricsCount: metricsCount), 'A');
            Assert.Equal(15f, moved.Metrics.BearingX);
            Assert.Equal(50, moved.Metrics.Width);
        }

        // A composite glyph follows its own bearing, not that of its parts.
        byte[] parts = SyntheticFonts.TrueType(squareShift: 50);
        Assert.Equal(10f, Drawn.Draw(parts, SyntheticFonts.Composite).Metrics.BearingX);
        Drawn composite = Drawn.Draw(SyntheticFonts.TrueType(compositeShift: -40), SyntheticFonts.Composite);
        Assert.Equal(6f, composite.Metrics.BearingX);
        Assert.Equal(90, composite.Metrics.Width);

        // Unless a part says that its metrics count for the whole glyph.
        byte[] marked = SyntheticFonts.TrueType(squareShift: 50, compositeShift: -40, partMetrics: true);
        Assert.Equal(15f, Drawn.Draw(marked, SyntheticFonts.Composite).Metrics.BearingX);
    }

    [Test]
    public void WithoutAFontMatrixACffOutlineIsInFontUnits()
    {
        foreach (bool cid in new[] { false, true })
        {
            GlyphMetrics m = Drawn.Draw(SyntheticFonts.Cff(cid, unitsPerEm: 2048), SyntheticFonts.Box).Metrics;
            Assert.Near(650 * 100 / 2048.0, m.Advance, 1e-4);
            Assert.Equal(4f, m.BearingX); // 100 and 600 units are 4.9 and 29.3 pixels.
            Assert.Equal(26, m.Width);
            Assert.Equal(35, m.Height);
        }
    }

    [Test]
    public void FontDictionariesThatShareAHugePrivateDictionaryAreRefused()
    {
        static byte[] Font(int size)
        {
            byte[] fdSelect = new Bytes().U8(3).U16(1, 0).U8(0).U16(2).ToArray();
            (int, int)[] dictionaries = Enumerable.Repeat((0, size), 256).ToArray();
            return SyntheticFonts.CidOf([SyntheticFonts.CharString(new byte[] { 14 })], new byte[size], dictionaries, fdSelect);
        }

        Assert.True(FontFile.TryLoad(Font(4096), out _, out string error), error);
        Assert.False(FontFile.TryLoad(Font(4097), out _, out error));
        Assert.True(error.Contains("dictionary", StringComparison.Ordinal), error);
    }

    [Test]
    public void FlexOperatorsEqualTheirTwoCurves()
    {
        byte[] curve = [8], hflex = [12, 34], hflex1 = [12, 36], flex1 = [12, 37], end = [14], move = [21];
        static byte[] C(params object[] parts) => SyntheticFonts.CharString(parts);

        byte[] font = SyntheticFonts.CffOf(
            C(0, 0, move, 100, 100, 200, 100, 100, 100, 100, hflex, end),
            C(0, 0, move, 100, 0, 100, 200, 100, 0, 100, 0, 100, -200, 100, 0, curve, end),
            C(0, 0, move, 100, 50, 100, 100, 100, 100, 100, -60, 100, hflex1, end),
            C(0, 0, move, 100, 50, 100, 100, 100, 0, 100, 0, 100, -60, 100, -90, curve, end),
            C(0, 0, move, 100, 50, 100, 60, 100, 0, 100, -20, 100, -60, 100, flex1, end),
            C(0, 0, move, 100, 50, 100, 60, 100, 0, 100, -20, 100, -60, 100, -30, curve, end),
            C(0, 0, move, 50, 100, 60, 100, 0, 100, -20, 100, -60, 100, 100, flex1, end),
            C(0, 0, move, 50, 100, 60, 100, 0, 100, -20, 100, -60, 100, -30, 100, curve, end));
        for (char c = 'A'; c <= 'G'; c += (char)2)
        {
            Drawn flex = Drawn.Draw(font, c);
            Drawn curves = Drawn.Draw(font, c + 1);
            Assert.True(flex.Ink > 100, $"{c} is empty");
            Assert.Equal(curves.Metrics, flex.Metrics);
            Assert.SequenceEqual(curves.Pixels, flex.Pixels);
        }
    }

    [Test]
    public void HintMaskCountsTheStemsThatPrecedeIt()
    {
        // Four stems declared and five left on the stack make two mask bytes. Read as operators they would move the pen.
        byte[] font = SyntheticFonts.CffOf(SyntheticFonts.CharString(
            33, 1, 1, 1, 1, 1, 1, 1, 1, new byte[] { 18 }, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, new byte[] { 19, 21, 21 },
            100, 0, new byte[] { 21 }, 500, 700, -500, new byte[] { 6, 14 }));
        Assert.Equal(new GlyphMetrics(50, 70, 10, 70, 65), Drawn.Draw(font, 'A').Metrics);
    }

    [Test]
    public void EachFontDictionaryHasItsOwnSubroutines()
    {
        static byte[] Box(int x, int y) => SyntheticFonts.CharString(x, y, new byte[] { 21 }, 500, 700, -500, new byte[] { 6, 11 });
        byte[] first = SyntheticFonts.PrivateWithSubroutines(Box(100, 0));
        byte[] second = SyntheticFonts.PrivateWithSubroutines(Box(300, 100));
        byte[] call = SyntheticFonts.CharString(-107, new byte[] { 10, 14 });

        // Format 0: one byte per glyph.
        byte[] fdSelect = [0, 0, 0, 1];
        byte[] font = SyntheticFonts.CidOf([call, call], [.. first, .. second], [(0, 6), (first.Length, 6)], fdSelect);
        Assert.Equal(new GlyphMetrics(50, 70, 10, 70, 65), Drawn.Draw(font, 'A').Metrics);
        Assert.Equal(new GlyphMetrics(50, 70, 30, 80, 65), Drawn.Draw(font, 'B').Metrics);
    }

    [Test]
    public void TrueTypeContoursMayStartOffTheCurveAndMayBeEmpty()
    {
        // The same three points, starting with the control point and with a point on the curve.
        byte[] offFirst = new Bytes().U16(1, 0, 0, 600, 600, 2, 0).U8(0, 1, 1).U16(0, 600, 0).U16(0, 0, 600).ToArray();
        byte[] onFirst = new Bytes().U16(1, 0, 0, 600, 600, 2, 0).U8(1, 1, 0).U16(600, 0, -600).U16(0, 600, -600).ToArray();

        // Four control points, and the same with the points between them written out.
        byte[] allOff = new Bytes().U16(1, 0, 0, 600, 600, 3, 0).U8(0, 0, 0, 0).U16(0, 600, 0, -600).U16(0, 0, 600, 0).ToArray();
        byte[] written = new Bytes().U16(1, 0, 0, 600, 600, 7, 0).U8(1, 0, 1, 0, 1, 0, 1, 0)
            .U16(0, 0, 300, 300, 0, 0, -300, -300).U16(300, -300, 0, 0, 300, 300, 0, 0).ToArray();

        // Two contours with the same end point: the second one is empty.
        byte[] square = new Bytes().U16(1, 100, 0, 600, 500, 3, 0).U8(1, 1, 1, 1).U16(100, 0, 500, 0).U16(0, 500, 0, -500).ToArray();
        byte[] empty = new Bytes().U16(3, 100, 0, 600, 500, 3, 3, 3, 0).U8(1, 1, 1, 1).U16(100, 0, 500, 0).U16(0, 500, 0, -500).ToArray();

        byte[] font = SyntheticFonts.TrueTypeOf(offFirst, onFirst, allOff, written, square, empty);
        for (char c = 'A'; c <= 'E'; c += (char)2)
        {
            Drawn a = Drawn.Draw(font, c);
            Drawn b = Drawn.Draw(font, c + 1);
            Assert.True(a.Ink > 100, $"{c} is empty");
            Assert.Equal(b.Metrics, a.Metrics);
            Assert.SequenceEqual(b.Pixels, a.Pixels);
        }
    }

    [Test]
    public void ACompositePartTurnsByItsMatrix()
    {
        byte[] square = new Bytes().U16(1, 100, 0, 600, 500, 3, 0).U8(1, 1, 1, 1).U16(100, 0, 500, 0).U16(0, 500, 0, -500).ToArray();

        // A quarter turn (x' = -y, y' = x), then 700 units to the right.
        byte[] turned = new Bytes().U16(-1, 200, 100, 700, 600).U16(0x83, 1, 700, 0, 0, 0x4000, -0x4000, 0).ToArray();
        Drawn drawn = Drawn.Draw(SyntheticFonts.TrueTypeOf(square, turned), 'B');
        Assert.Equal(new GlyphMetrics(50, 50, 20, 60, 65), drawn.Metrics);
        Assert.Equal(50.0 * 50, drawn.Ink);
    }

    [Test]
    public void CharacterMapsOfFormat6AndWithRangeOffsetsFindGlyphs()
    {
        byte[] trimmed = new Bytes().U16(6, 16, 0, 'A', 3, 2, 1, 0).ToArray();

        // Format 4: 'A' to 'C' go through the glyph array, the first delta being added to what is found there.
        byte[] direct = new Bytes().U16(4, 38, 0, 4, 0, 0, 0).U16('C', 0xFFFF).U16(0).U16('A', 0xFFFF).U16(0, 1).U16(4, 0)
            .U16(2, 1, 0).ToArray();
        byte[] shifted = new Bytes().U16(4, 38, 0, 4, 0, 0, 0).U16('C', 0xFFFF).U16(0).U16('A', 0xFFFF).U16(1, 1).U16(4, 0)
            .U16(1, 0xFFFF + 1, 0).ToArray();

        foreach ((byte[] map, int a, int b) in new[] { (trimmed, 2, 1), (direct, 2, 1), (shifted, 2, 0) })
        {
            FontFile font = FontFile.Load(SyntheticFonts.TrueTypeWithMap(map));
            Assert.Equal(a, font.FindGlyph('A'));
            Assert.Equal(b, font.FindGlyph('B'));
            Assert.Equal(0, font.FindGlyph('C'));
            Assert.Equal(0, font.FindGlyph('D'));
            Assert.Equal(0, font.FindGlyph('@'));
        }
    }

    [Test]
    public void AGlyphOfTooManySegmentsIsRefused()
    {
        // Diagonals: across the whole glyph they are the costliest outline per piece, short ones only add to the count.
        static byte[] Zigzag(int lines, int length)
        {
            var parts = new List<object> { 0, 0, new byte[] { 21 } };
            for (int i = 0; i < lines; i += 16)
            {
                for (int k = 0; k < 16; k++)
                {
                    int step = k % 2 == 0 ? length : -length;
                    parts.Add(step);
                    parts.Add(step);
                }

                parts.Add(new byte[] { 5 });
            }

            parts.Add(new byte[] { 14 });
            return SyntheticFonts.CharString([.. parts]);
        }

        using var set = new FontSet();
        set.Add("f", FontFile.Load(SyntheticFonts.CffOf(
            Zigzag(8000, 10), Zigzag(8208, 10), Zigzag(496, 990), Zigzag(528, 990))));
        Assert.True(set.TryOpen("f", 512, false, out int font, out _));
        Assert.True(set.TryMeasure(font, 'A', out _));
        Assert.False(set.TryMeasure(font, 'B', out _));
        Assert.True(set.TryMeasure(font, 'C', out _));
        Assert.False(set.TryMeasure(font, 'D', out _));
    }
}
