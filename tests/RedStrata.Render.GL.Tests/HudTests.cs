using System;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Tests for the HUD font, atlas and vertex math (no GL context required).</summary>
public sealed class HudTests
{
    [Test]
    public void VertexHasNineFloatsAndLayer()
    {
        Assert.Equal(9, HudVertices.FloatsPerVertex);
        Span<float> buf = stackalloc float[HudVertices.FloatsPerQuad];
        HudVertices.AppendQuad(buf, 0, 0, 8, 8, 0, 0, 1, 1, 1, 1, 1, 1, 7f);
        for (int v = 0; v < 6; v++)
        {
            Assert.Equal(7f, buf[v * HudVertices.FloatsPerVertex + 8]);
        }
    }

    [Test]
    public void FontQuadsDefaultToLayerMinusOne()
    {
        Span<float> buf = stackalloc float[HudVertices.FloatsPerQuad];
        HudVertices.AppendQuad(buf, 0, 0, 8, 8, 0, 0, 1, 1, 1, 1, 1, 1);
        for (int v = 0; v < 6; v++)
        {
            Assert.Equal(-1f, buf[v * HudVertices.FloatsPerVertex + 8]);
        }
    }

    [Test]
    public void NineSliceEmitsNineQuadsCoveringRect()
    {
        float[] buf = new float[HudVertices.FloatsPerNineSlice];
        int written = HudVertices.AppendNineSlice(buf, 3, 10, 20, 100, 50, 8, 1, 1, 1, 1);
        Assert.Equal(9 * HudVertices.FloatsPerQuad, written);
        float maxX = 0f;
        float maxY = 0f;
        for (int v = 0; v < 54; v++)
        {
            maxX = Math.Max(maxX, buf[v * HudVertices.FloatsPerVertex]);
            maxY = Math.Max(maxY, buf[v * HudVertices.FloatsPerVertex + 1]);
            Assert.Equal(3f, buf[v * HudVertices.FloatsPerVertex + 8]);
        }

        Assert.Equal(110f, maxX);
        Assert.Equal(70f, maxY);
        // First quad is the top-left corner: 8x8 pixels, source uv 0..0.25.
        Assert.Equal(18f, buf[HudVertices.FloatsPerVertex * 2]);
        Assert.Equal(0.25f, buf[HudVertices.FloatsPerVertex * 2 + 2]);
    }

    private static int LitPixels(ReadOnlySpan<byte> glyph)
    {
        int n = 0;
        for (int row = 0; row < 8; row++)
        {
            for (int col = 0; col < 8; col++)
            {
                if ((glyph[row] & (0x80 >> col)) != 0) n++;
            }
        }
        return n;
    }

    [Test]
    public void FontHas8BytesPerGlyph()
    {
        Assert.Equal(Font8x8.GlyphCount * 8, Font8x8.Data.Length);
    }

    [Test]
    public void LettersAndDigitsHaveEnoughLitPixels()
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        foreach (char c in chars)
        {
            int lit = LitPixels(Font8x8.Glyph(c));
            Assert.True(lit >= 6, "glyph '" + c + "' has only " + lit + " lit pixels");
        }
    }

    [Test]
    public void GlyphsAreDistinct()
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        for (int i = 0; i < chars.Length; i++)
        {
            for (int j = i + 1; j < chars.Length; j++)
            {
                bool same = Font8x8.Glyph(chars[i]).SequenceEqual(Font8x8.Glyph(chars[j]));
                Assert.False(same, "glyphs '" + chars[i] + "' and '" + chars[j] + "' are identical");
            }
        }
    }

    [Test]
    public void RussianAndPunctuationHaveTheirOwnGlyphs()
    {
        const string russian = "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя";
        const string all = russian + "«»—–…№°";
        Assert.Equal(66, russian.Length);
        byte[] atlas = HudVertices.BuildAtlasPixels();
        for (int i = 0; i < all.Length; i++)
        {
            ReadOnlySpan<byte> glyph = Font8x8.Glyph(all[i]);
            Assert.True(LitPixels(glyph) >= 6, $"{all[i]} is empty");
            Assert.False(glyph.SequenceEqual(Font8x8.Glyph('?')), $"{all[i]} is a question mark");
            for (int j = i + 1; j < all.Length; j++)
            {
                Assert.False(glyph.SequenceEqual(Font8x8.Glyph(all[j])), $"{all[i]} and {all[j]} are the same");
            }

            // The atlas cell shows the glyph.
            HudVertices.GlyphUv(all[i], out float u0, out float v0, out float u1, out float v1);
            Assert.True(u1 <= 1 && v1 <= 1);
            int lit = 0;
            for (int p = 0; p < 64; p++)
            {
                int x = (int)MathF.Round(u0 * HudVertices.AtlasWidth) + (p % 8), y = (int)MathF.Round(v0 * HudVertices.AtlasHeight) + (p / 8);
                lit += atlas[(y * HudVertices.AtlasWidth) + x] != 0 ? 1 : 0;
            }

            Assert.Equal(LitPixels(glyph), lit);
        }
    }

    [Test]
    public void UnknownCharacterUsesQuestionMark()
    {
        Assert.True(Font8x8.Glyph('\u00e9').SequenceEqual(Font8x8.Glyph('?')), "unknown characters should map to '?'");
    }

    [Test]
    public void MeasureTextHandlesMultipleLines()
    {
        var one = HudRenderer.MeasureText("abc", 2f);
        Assert.Equal(48f, one.W);
        Assert.Equal(16f, one.H);

        var two = HudRenderer.MeasureText("abcd\nxy", 1f);
        Assert.Equal(32f, two.W);
        Assert.Equal(16f, two.H);
    }

    [Test]
    public void AppendQuadWritesCorrectCornersAndUv()
    {
        Span<float> buf = stackalloc float[HudVertices.FloatsPerQuad];
        int written = HudVertices.AppendQuad(buf, 10f, 20f, 30f, 40f, 0.25f, 0.5f, 0.75f, 1f, 1f, 0.5f, 0.25f, 0.8f);
        Assert.Equal(HudVertices.FloatsPerQuad, written);

        // Vertex 0 = TL, 1 = TR, 2 = BR, 3 = TL, 4 = BR, 5 = BL. Layout: x,y,u,v,r,g,b,a.
        Assert.Equal(10f, buf[0]);
        Assert.Equal(20f, buf[1]);
        Assert.Equal(0.25f, buf[2]);
        Assert.Equal(0.5f, buf[3]);
        Assert.Equal(1f, buf[4]);
        Assert.Equal(0.5f, buf[5]);
        Assert.Equal(0.25f, buf[6]);
        Assert.Equal(0.8f, buf[7]);

        Assert.Equal(40f, buf[HudVertices.FloatsPerVertex * 1 + 0]);
        Assert.Equal(20f, buf[HudVertices.FloatsPerVertex * 1 + 1]);
        Assert.Equal(0.75f, buf[HudVertices.FloatsPerVertex * 1 + 2]);
        Assert.Equal(0.5f, buf[HudVertices.FloatsPerVertex * 1 + 3]);

        Assert.Equal(40f, buf[HudVertices.FloatsPerVertex * 2 + 0]);
        Assert.Equal(60f, buf[HudVertices.FloatsPerVertex * 2 + 1]);
        Assert.Equal(0.75f, buf[HudVertices.FloatsPerVertex * 2 + 2]);
        Assert.Equal(1f, buf[HudVertices.FloatsPerVertex * 2 + 3]);

        Assert.Equal(10f, buf[HudVertices.FloatsPerVertex * 5 + 0]);
        Assert.Equal(60f, buf[HudVertices.FloatsPerVertex * 5 + 1]);
        Assert.Equal(0.25f, buf[HudVertices.FloatsPerVertex * 5 + 2]);
        Assert.Equal(1f, buf[HudVertices.FloatsPerVertex * 5 + 3]);
    }

    [Test]
    public void AppendQuadRejectsShortBuffer()
    {
        Span<float> small = stackalloc float[HudVertices.FloatsPerQuad - 1];
        bool threw = false;
        try
        {
            HudVertices.AppendQuad(small, 0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 1, 1);
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Assert.True(threw, "short destination must throw ArgumentException");
    }

    [Test]
    public void AtlasUvForAMapsToCellOneRowTwo()
    {
        HudVertices.GlyphUv('A', out float u0, out float v0, out float u1, out float v1);
        Assert.Equal(8f / 128f, u0);
        Assert.Equal(16f / HudVertices.AtlasHeight, v0);
        Assert.Equal(16f / 128f, u1);
        Assert.Equal(24f / HudVertices.AtlasHeight, v1);
    }
}
