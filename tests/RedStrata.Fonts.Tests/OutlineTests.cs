using System;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

public sealed class OutlineTests
{
    [Test]
    public void CffRectangleHasExactCoverageBearingsAndAdvance()
    {
        Drawn box = Drawn.Draw(SyntheticFonts.Cff(), SyntheticFonts.Box);
        Assert.Equal(new GlyphMetrics(50, 70, 10, 70, 65), box.Metrics);
        Assert.Equal(50.0 * 70, box.Ink);

        // Half a pixel to the right, below the baseline.
        Drawn shifted = Drawn.Draw(SyntheticFonts.Cff(), SyntheticFonts.ShiftedBox);
        Assert.Equal(new GlyphMetrics(51, 70, 10, 50, 65), shifted.Metrics);
        Assert.Equal(128, shifted.At(0, 35));
        Assert.Equal(255, shifted.At(1, 35));
        Assert.Equal(128, shifted.At(50, 35));
    }

    [Test]
    public void ReverseContourIsAHole()
    {
        Drawn drawn = Drawn.Draw(SyntheticFonts.Cff(), SyntheticFonts.Hole);
        Assert.Equal(0, drawn.At(25, 45));
        Assert.Equal(255, drawn.At(5, 45));
        Assert.Equal((50.0 * 70) - (30 * 50), drawn.Ink);
    }

    [Test]
    public void CurveAreasAreExact()
    {
        // Area of the closed cubic by Green's theorem; three-point Gauss quadrature is exact for it.
        double cubic = 0;
        foreach ((double t, double weight) in new[] { (0.5 - Math.Sqrt(0.15), 5 / 18.0), (0.5, 8 / 18.0), (0.5 + Math.Sqrt(0.15), 5 / 18.0) })
        {
            double u = 1 - t;
            double x = (u * u * u * 600) + (3 * u * u * t * 600) + (3 * u * t * t * 331);
            double y = (3 * u * u * t * 331) + (3 * u * t * t * 600) + (t * t * t * 600);
            double dx = (3 * u * u * 0) + (6 * u * t * (331 - 600)) + (3 * t * t * -331);
            double dy = (3 * u * u * 331) + (6 * u * t * (600 - 331)) + 0;
            cubic += weight * ((x * dy) - (y * dx)) / 2;
        }

        Assert.Near(cubic / 100, Drawn.Draw(SyntheticFonts.Cff(), SyntheticFonts.Curve).Ink, 2.5, "cubic");

        // A parabola covers two thirds of the triangle of its three points.
        Assert.Near(2.0 / 3 * (60 * 60 / 2.0), Drawn.Draw(SyntheticFonts.TrueType(), SyntheticFonts.Parabola).Ink, 2.5, "quadratic");
    }

    [Test]
    public void SubroutinesAccentsAndFlexDrawTheSameShapes()
    {
        byte[] font = SyntheticFonts.Cff();
        Drawn box = Drawn.Draw(font, SyntheticFonts.Box);
        Drawn called = Drawn.Draw(font, SyntheticFonts.BySubroutines);
        Assert.Equal(box.Metrics, called.Metrics);
        Assert.SequenceEqual(box.Pixels, called.Pixels);

        // The box and, 10 pixels higher, the box with the hole, which fills it again.
        Drawn accented = Drawn.Draw(font, SyntheticFonts.Accented);
        Assert.Equal(new GlyphMetrics(50, 80, 10, 80, 65), accented.Metrics);
        Assert.Equal(50.0 * 80, accented.Ink);

        Assert.SequenceEqual(Drawn.Draw(font, SyntheticFonts.FlexAsCurves).Pixels, Drawn.Draw(font, SyntheticFonts.Flex).Pixels);
    }

    [Test]
    public void CidKeyedCffDrawsLikeTheNameKeyedOne()
    {
        foreach (int codePoint in new[] { SyntheticFonts.Box, SyntheticFonts.BySubroutines, SyntheticFonts.Curve })
        {
            Drawn plain = Drawn.Draw(SyntheticFonts.Cff(), codePoint);
            Drawn cid = Drawn.Draw(SyntheticFonts.Cff(cid: true), codePoint);
            Assert.Equal(plain.Metrics, cid.Metrics);
            Assert.SequenceEqual(plain.Pixels, cid.Pixels);
        }
    }

    [Test]
    public void CompositeGlyphPlacesItsScaledParts()
    {
        Drawn drawn = Drawn.Draw(SyntheticFonts.TrueType(), SyntheticFonts.Composite);
        Assert.Equal(new GlyphMetrics(90, 85, 10, 85, 65), drawn.Metrics);
        Assert.Equal((50.0 * 50) + (25 * 25), drawn.Ink);
        Assert.Equal(255, drawn.At(70, 5)); // The small square at the upper right.
        Assert.Equal(0, drawn.At(5, 5));
    }

    [Test]
    public void CmapCoversSupplementaryPlanesAndCollectionsHaveBothFaces()
    {
        byte[] collection = SyntheticFonts.Collection();
        Assert.Equal(2, FontFile.CountFaces(collection));
        for (int face = 0; face < 2; face++)
        {
            FontFile font = FontFile.Load(collection, face);
            Assert.Equal("Synthetic", font.FamilyName);
            Assert.Equal("Regular", font.StyleName);
            Assert.False(font.IsBold);
            Assert.True(font.HasGlyph('A') && font.HasGlyph(SyntheticFonts.Smiley));
            Assert.False(font.HasGlyph('?') || font.HasGlyph(0x1F601) || font.HasGlyph(-1) || font.HasGlyph(int.MaxValue));
            Assert.Equal(Drawn.Draw(collection, 'A', face: face).Metrics, Drawn.Draw(collection, SyntheticFonts.Smiley, face: face).Metrics);
        }

        Assert.Equal(7, FontFile.Load(collection, 0).GlyphCount);
        Assert.Equal(12, FontFile.Load(collection, 1).GlyphCount);
        Assert.Throws<FontFormatException>(() => FontFile.Load(collection, 2));

        // Format 4 alone, when format 12 is not offered.
        byte[] font4 = SyntheticFonts.Cff();
        int cmap = System.Text.Encoding.Latin1.GetString(font4).IndexOf("cmap", StringComparison.Ordinal);
        int table = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(font4.AsSpan(cmap + 8));
        font4[table + 3] = 1;
        FontFile basic = FontFile.Load(font4);
        Assert.True(basic.HasGlyph('A') && basic.HasGlyph('x'));
        Assert.False(basic.HasGlyph(SyntheticFonts.Smiley) || basic.HasGlyph('y'));
    }

    [Test]
    public void SmallSizesPutTheXHeightOnAWholePixel()
    {
        // The x-height of 500 units is 6.5 pixels at 13 pixels and is stretched to 7.
        Drawn low = Drawn.Draw(SyntheticFonts.Cff(), SyntheticFonts.LowBox, 13);
        Assert.Equal(7, low.Metrics.Height);
        Assert.Equal(7f, low.Metrics.BearingY);
        Assert.Equal(255, low.At(2, 0));

        using var set = new FontSet();
        set.Add("f", FontFile.Load(SyntheticFonts.Cff()));
        Assert.True(set.TryOpen("f", 100, false, out _, out FontMetrics large));
        Assert.Equal(new FontMetrics(80, 20, 109), large);
        Assert.True(set.TryOpen("f", 13, false, out _, out FontMetrics small));
        Assert.Near(SyntheticFonts.Ascender * 7 / 500.0, small.Ascent, 1e-4);
    }

    [Test]
    public void UnreadableKindsAreRefusedWithAReason()
    {
        foreach ((byte[] data, string word) in new (byte[], string)[]
        {
            ("wOFF\0\0\0\0\0\0\0\0"u8.ToArray(), "WOFF"),
            ("wOF2\0\0\0\0\0\0\0\0"u8.ToArray(), "WOFF"),
            ("GIF89a......"u8.ToArray(), "not an OpenType"),
            (Rename(SyntheticFonts.Cff(), "CFF ", "CFF2"), "CFF2"),
            (Rename(SyntheticFonts.Cff(), "CFF ", "EBDT"), "Bitmap"),
            (new byte[(64 << 20) + 1], "larger"),
        })
        {
            Assert.False(FontFile.TryLoad(data, out FontFile? font, out string error));
            Assert.Null(font);
            Assert.True(error.Contains(word, StringComparison.Ordinal), error);
        }
    }

    private static byte[] Rename(byte[] font, string from, string to)
    {
        int at = System.Text.Encoding.Latin1.GetString(font).IndexOf(from, StringComparison.Ordinal);
        System.Text.Encoding.Latin1.GetBytes(to).CopyTo(font, at);
        return font;
    }
}
