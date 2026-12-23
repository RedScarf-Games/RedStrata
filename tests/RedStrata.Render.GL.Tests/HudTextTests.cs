using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Text, clip and batches of the HUD, seen through a fake OpenGL.</summary>
public sealed class HudTextTests
{
    /// <summary>
    /// Every glyph is a box of <see cref="Side"/> pixels filled with a value that depends on the character, standing on the baseline. Advance:
    /// one pixel more. Ascent is 3/4 of the size, descent 1/4.
    /// </summary>
    internal sealed class FakeFonts : IFontRasterizer
    {
        public HashSet<int> Handles { get; } = new();

        public int Opened { get; private set; }

        public int Rasterized { get; private set; }

        public string Family { get; private set; } = "";

        public int Side { get; init; } = 10;

        public Func<float, bool> CanOpen { get; init; } = _ => true;

        public Func<int, bool> Has { get; init; } = _ => true;

        public FontMetrics? Metrics { get; init; }

        public GlyphMetrics? Glyph { get; init; }

        public static byte ValueOf(int codePoint) => (byte)(1 + (codePoint % 255));

        public bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics)
        {
            Family = family;
            font = ++Opened;
            metrics = Metrics ?? new FontMetrics(pixelSize * 0.75f, pixelSize * 0.25f, pixelSize);
            if (CanOpen(pixelSize))
            {
                Handles.Add(font);
                return true;
            }

            return false;
        }

        public bool TryMeasure(int font, int codePoint, out GlyphMetrics m)
        {
            Assert.True(Handles.Contains(font));
            m = codePoint == ' ' ? new GlyphMetrics(0, 0, 0, 0, Side + 1) : Glyph ?? new GlyphMetrics(Side, Side, 0, Side, Side + 1);
            return Has(codePoint);
        }

        public bool Rasterize(int font, int codePoint, Span<byte> alpha8)
        {
            Assert.True(Handles.Contains(font) && Has(codePoint));
            Assert.Equal(Side * Side, alpha8.Length);
            Rasterized++;
            alpha8.Fill(ValueOf(codePoint));
            return true;
        }

        public void Close(int font) => Assert.True(Handles.Remove(font));

        public void Dispose()
        {
        }
    }

    private static HudRenderer Hud(IFontRasterizer? fonts = null)
    {
        var hud = new HudRenderer(FakeGl.Create());
        if (fonts is not null)
        {
            hud.SetFont(fonts, "Test");
        }

        return hud;
    }

    private static List<FakeGl.Quad> Text(HudRenderer hud, string text, float x = 0, float y = 0, float size = 16, bool bold = false) =>
        FakeGl.Frame(hud, 1000, 1000, () => hud.DrawText(text, x, y, size, 0xffffffff, bold));

    private static string Places(IEnumerable<FakeGl.Quad> quads) => string.Join(' ', quads.Select(q => $"{q.X},{q.Y},{q.W}"));

    [Test]
    public void TheBlockyFontUsesWholeMultiples()
    {
        var hud = Hud();
        foreach ((float size, float glyph) in new[] { (1f, 8f), (8f, 8f), (12f, 16f), (16f, 16f), (19f, 16f), (24f, 24f), (33f, 32f) })
        {
            List<FakeGl.Quad> quads = Text(hud, "Ёa", 3.4f, 100, size);
            float top = MathF.Round(100 + ((size - glyph) / 2));
            Assert.Equal($"3,{top},{glyph} {3 + glyph},{top},{glyph}", Places(quads));
            Assert.Equal(glyph * 2, hud.MeasureText("Ёa", size, true));
        }

        // The same glyphs as the old overload, and lines.
        Assert.Equal("0,0,16 0,20,16 32,20,16", Places(Text(hud, "a\nb c")));
        Assert.Equal(48f, hud.MeasureText("a\nb c", 16, false));
        Assert.Equal(0xffffffffu, Text(hud, "a")[0].Argb);

        // One character outside the BMP is one '?'; no size means no text.
        Assert.Equal(1, Text(hud, "\ud83d\ude00").Count);
        foreach (float size in new[] { 0, -5, float.NaN, float.PositiveInfinity })
        {
            Assert.Equal(0, Text(hud, "abc", size: size).Count);
            Assert.Equal(0f, hud.MeasureText("abc", size, false));
        }
    }

    [Test]
    public void SmoothTextStandsOnWholePixelsAndTheSharedBaseline()
    {
        var fonts = new FakeFonts();
        var hud = Hud(fonts);
        List<FakeGl.Quad> quads = Text(hud, "a b", 5.4f, 20.6f);
        Assert.Equal("Test", fonts.Family);

        // Line top 21, baseline (16 + 12 - 4) / 2 = 12 below it.
        Assert.Equal("5,23,10 27,23,10", Places(quads));
        Assert.True(quads.All(q => q.Layer == -2));
        Assert.Equal(33f, hud.MeasureText("a b", 16, false));
        Assert.Equal(33f, hud.MeasureText("a\na b\nab", 16, false));
        Assert.Equal(1, fonts.Opened);
        Text(hud, "a", size: 16.3f);
        Assert.Equal(1, fonts.Opened);
        Text(hud, "a", bold: true);
        Assert.Equal((2, 3), (fonts.Opened, fonts.Rasterized));
        Text(hud, "ab a");
        Assert.Equal(3, fonts.Rasterized);
        hud.SetFont(null);
        Assert.Equal(0, fonts.Handles.Count);
        Assert.Equal(-1f, Text(hud, "a")[0].Layer);
    }

    [Test]
    public void AFontThatCannotBeOpenedFallsBackToTheBlockyOne()
    {
        string expected = string.Join(' ', Text(Hud(), "Привет"));
        foreach (FakeFonts fonts in new[]
        {
            new FakeFonts { CanOpen = _ => false },
            new FakeFonts { Metrics = new FontMetrics(float.NaN, 4, 16) },
            new FakeFonts { Metrics = new FontMetrics(0, 4, 16) },
            new FakeFonts { Metrics = new FontMetrics(12, float.PositiveInfinity, 16) },
        })
        {
            var hud = Hud(fonts);
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(expected, string.Join(' ', Text(hud, "Привет")));
            }

            Assert.Equal(96f, hud.MeasureText("Привет", 16, false));
            Assert.Equal((1, 0), (fonts.Opened, fonts.Handles.Count)); // Tried once, and closed if it was open.
        }

        // Only one size fails.
        var mixed = Hud(new FakeFonts { CanOpen = size => size != 16 });
        Assert.Equal((-1f, -2f), (Text(mixed, "a")[0].Layer, Text(mixed, "a", size: 20)[0].Layer));
    }

    [Test]
    public void AMissingCharacterIsAQuestionMark()
    {
        var fonts = new FakeFonts { Has = c => c is 'a' or '?' };
        var hud = Hud(fonts);
        Assert.Equal(3, Text(hud, "a\u0416\ud83d").Count);
        Assert.SequenceEqual(new[] { FakeFonts.ValueOf('a'), FakeFonts.ValueOf('?'), FakeFonts.ValueOf('?') },
            FakeGl.Uploads.Select(u => u.Bitmap.Pixels[0]).ToArray());

        // Not even that one, or metrics that make no sense: nothing is drawn.
        Assert.Equal(0, Text(Hud(new FakeFonts { Has = _ => false }), "ab").Count);
        foreach (GlyphMetrics bad in new[]
        {
            new GlyphMetrics(5000, 5, 0, 0, 5), new GlyphMetrics(-1, 5, 0, 0, 5), new GlyphMetrics(5, 5, float.NaN, 0, 5),
            new GlyphMetrics(5, 5, 0, 0, float.PositiveInfinity),
        })
        {
            hud = Hud(new FakeFonts { Glyph = bad });
            Assert.Equal(0, Text(hud, "ab").Count);
            Assert.True(float.IsFinite(hud.MeasureText("ab", 16, false)));
        }
    }

    [Test]
    public void AFullAtlasStartsAgainWithoutLosingText()
    {
        // 10 x 10 glyphs fit; the text has 250 different ones, so the atlas starts again twice in one call.
        var fonts = new FakeFonts { Side = 100 };
        var hud = Hud(fonts);
        string text = string.Concat(Enumerable.Range(0, 250).Select(i => (char)('0' + i)));
        for (int frame = 0; frame < 2; frame++)
        {
            FakeGl.Uploads.Clear();
            List<FakeGl.Quad> quads = Text(hud, "0" + text);
            Assert.Equal(251, quads.Count);
            Assert.True(FakeGl.Draws.Count >= 3, $"{FakeGl.Draws.Count} draws");
            CheckBitmaps("0" + text, frame > 0);
        }
    }

    /// <summary>Replays the uploads: at every draw call, each quad's place in the atlas has the bitmap of its character.</summary>
    private static void CheckBitmaps(string text, bool startsUnknown)
    {
        const int side = SmoothFont.AtlasSize;
        var atlas = new byte[side * side];
        int upload = 0, next = 0;
        for (int draw = 0; draw < FakeGl.Draws.Count; draw++)
        {
            for (; upload < FakeGl.Uploads.Count && FakeGl.Uploads[upload].DrawsBefore <= draw; upload++)
            {
                FakeGl.Upload u = FakeGl.Uploads[upload].Bitmap;
                for (int y = 0; y < u.H; y++)
                {
                    u.Pixels.AsSpan(y * u.W, u.W).CopyTo(atlas.AsSpan(((u.Y + y) * side) + u.X));
                }
            }

            foreach (FakeGl.Quad q in FakeGl.Draws[draw])
            {
                byte expected = FakeFonts.ValueOf(text[next++]);
                int x0 = (int)MathF.Round(q.U0 * side), y0 = (int)MathF.Round(q.V0 * side);
                int x1 = (int)MathF.Round(q.U1 * side) - 1, y1 = (int)MathF.Round(q.V1 * side) - 1;
                byte first = atlas[(y0 * side) + x0], last = atlas[(y1 * side) + x1];
                Assert.True((first == expected && last == expected) || (startsUnknown && draw == 0 && first == 0), $"character {next - 1}: {first} {last}");
            }
        }

        Assert.Equal(text.Length, next);
    }

    [Test]
    public void ManySizesCloseOldOnes()
    {
        var fonts = new FakeFonts();
        var hud = Hud(fonts);
        for (int size = 6; size < 106; size++)
        {
            Assert.Equal(1, Text(hud, "a", size: size).Count);
        }

        Assert.True(fonts.Handles.Count <= 32);
        Text(hud, "ab", size: 6);
        Assert.Equal(101, fonts.Rasterized); // 'a' kept its place in the atlas.
        Text(hud, "a", size: 5000);
        Text(hud, "a", size: 1);
        Assert.Equal(102, fonts.Rasterized); // Sizes are kept within 6 to 256, and 6 was there already.
    }

    [Test]
    public void ANewFontStartsWithAnEmptyAtlas()
    {
        var hud = Hud(new FakeFonts());
        var other = new FakeFonts();
        FakeGl.Frame(hud, 100, 100, () =>
        {
            hud.DrawText("a", 0, 0, 16, 0xffffffff, false);
            hud.SetFont(other, "Other");
            hud.DrawText("b", 0, 0, 16, 0xffffffff, false);
        });
        Assert.Equal((2, 2), (FakeGl.Draws.Count, FakeGl.Uploads.Count));
        Assert.Equal(1, FakeGl.Uploads[1].DrawsBefore);
        Assert.Equal(1, other.Rasterized);
    }

    [Test]
    public void ClipCutsPositionsAndTexture()
    {
        var hud = Hud();
        List<FakeGl.Quad> quads = FakeGl.Frame(hud, 100, 100, () =>
        {
            hud.SetClip(10, 20, 30, 40); // To (40, 60).
            hud.DrawSprite(0, 0, 0, 1, 1, 1, 1, 1, 1);
            hud.DrawRect(0, 0, 100, 100, 1, 0, 0, 1);
            hud.DrawRect(40, 20, 5, 5, 1, 0, 0, 1);
            hud.DrawRect(15, 25, 5, 5, 0, 1, 0, 1);
            hud.DrawText("A", 32, 52, 16, 0xffffffff, false);
            hud.ClearClip();
            hud.DrawRect(0, 0, 5, 5, 0, 0, 1, 1);
            hud.SetClip(0, 0, 0, 0);
            hud.DrawRect(0, 0, 5, 5, 0, 0, 1, 1);
        });
        Assert.Equal("10,20,30 15,25,5 32,52,8 0,0,5", Places(quads));
        Assert.True(quads[0].IsFlat && quads[0].U1 < 0);
        HudVertices.GlyphUv('A', out float u0, out float v0, out float u1, out float v1);
        Assert.Equal((u0, v0, (u0 + u1) / 2, (v0 + v1) / 2), (quads[2].U0, quads[2].V0, quads[2].U1, quads[2].V1));

        // Begin ends the clip.
        Assert.Equal(1, FakeGl.Frame(hud, 100, 100, () => hud.DrawRect(0, 0, 5, 5, 0, 0, 1, 1)).Count);
    }

    [Test]
    public void AFrameAllocatesNothing()
    {
        using NoGcScope scope = NoGcScope.Enter();
        GlApi gl = FakeGl.Create();
        var hud = new HudRenderer(gl);
        FakeGl.Recording = false;
        hud.SetSprites(new GlTextureArray(gl, 16, 16, 4, 1));
        hud.SetFont(new FakeFonts());
        void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                hud.Begin(640, 480);
                hud.DrawNineSlice(1, 0, 0, 100, 100, 4, 1, 1, 1, 1);
                hud.SetClip(10, 10, 50, 50);
                hud.DrawNineSlice(1, 0, 0, 100, 100, 4, 1, 1, 1, 1);
                hud.DrawText("Привет, мир", 0, 0, 16, 0xffffffff, i % 2 == 0);
                hud.DrawText("old", 0, 0, 2, 1, 1, 1, 1);
                hud.ClearClip();
                hud.DrawCrosshair();
                hud.End();
            }
        }

        Frames(100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames(1000);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
