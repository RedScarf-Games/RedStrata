using System;
using System.Collections.Generic;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

public sealed class FontSetTests
{
    private sealed class SystemFonts : IFontRasterizer
    {
        public readonly HashSet<int> Open = new();
        public bool Disposed;

        /// <summary>Characters that the system has no glyph for.</summary>
        public string Lacks = "";
        private int _next = 40;

        public bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics)
        {
            font = 0;
            metrics = default;
            if (family != "Installed")
            {
                return false;
            }

            Open.Add(font = _next++);
            metrics = new FontMetrics(1, 2, 3);
            return true;
        }

        public bool TryMeasure(int font, int codePoint, out GlyphMetrics m)
        {
            m = new GlyphMetrics(1, 1, 0, 0, 7);
            return Open.Contains(font) && !Lacks.Contains((char)codePoint);
        }

        public bool Rasterize(int font, int codePoint, Span<byte> alpha8)
        {
            if (!Open.Contains(font) || Lacks.Contains((char)codePoint))
            {
                return false;
            }

            alpha8[0] = 9;
            return true;
        }

        public void Close(int font) => Assert.True(Open.Remove(font), "closed a handle that is not open");

        public void Dispose() => Disposed = true;
    }

    [Test]
    public void FamiliesBoldAndFallbacks()
    {
        FontFile cff = FontFile.Load(SyntheticFonts.Cff());
        FontFile trueType = FontFile.Load(SyntheticFonts.TrueType());
        using var set = new FontSet();
        set.Add("Game", trueType, cff);
        set.Add("Plain", trueType);
        Assert.Throws<ArgumentException>(() => set.Add("GAME", cff));
        Assert.False(set.TryOpen("Other", 100, false, out _, out _));
        Assert.False(set.TryOpen("Game", float.NaN, false, out _, out _));
        Assert.False(set.TryOpen("Game", 513, false, out _, out _));

        Assert.True(set.TryOpen("game", 100, false, out int regular, out _));
        Assert.True(set.TryOpen("Game", 100, true, out int bold, out _));
        Assert.True(set.TryOpen("Plain", 100, true, out int plain, out _));
        Assert.Equal(50, Measure(set, regular, 'A').Height);
        Assert.Equal(70, Measure(set, bold, 'A').Height);
        Assert.Equal(50, Measure(set, plain, 'A').Height);

        // 'G' is in neither TrueType font; the first fallback that has it wins.
        Assert.False(set.TryMeasure(regular, 'G', out _));
        set.AddFallback(trueType);
        set.AddFallback(cff);
        Assert.True(set.TryMeasure(regular, 'G', out _));
        Assert.Equal(50, Measure(set, regular, 'A').Height);
        Assert.False(set.TryMeasure(regular, '?', out _), "nobody has it");

        set.Close(regular);
        Assert.False(set.TryMeasure(regular, 'A', out _));
    }

    [Test]
    public void SystemFontsAnswerForOtherFamiliesAndStayOwnedByTheCaller()
    {
        var system = new SystemFonts();
        var set = new FontSet(system);
        set.Add("Game", FontFile.Load(SyntheticFonts.Cff()));
        Assert.True(set.TryOpen("Installed", 12, false, out int first, out FontMetrics metrics));
        Assert.True(set.TryOpen("Installed", 14, false, out int second, out _));
        Assert.True(set.TryOpen("Game", 14, false, out int own, out _));
        Assert.False(set.TryOpen("Missing", 14, false, out _, out _));
        Assert.Equal(new FontMetrics(1, 2, 3), metrics);
        Assert.True(first != own && second != own);
        Assert.Equal(7f, Measure(set, first, 'A').Advance);
        byte[] pixel = new byte[1];
        Assert.True(set.Rasterize(second, 'A', pixel));
        Assert.Equal((byte)9, pixel[0]);

        set.Close(first);
        Assert.Equal(1, system.Open.Count);
        set.Dispose();
        set.Dispose();
        Assert.Equal(0, system.Open.Count);
        Assert.False(system.Disposed);
        Assert.False(set.TryMeasure(own, 'A', out _));
        Assert.Throws<ObjectDisposedException>(() => set.TryOpen("Game", 14, false, out _, out _));
    }

    [Test]
    public void FallbacksFillWhatTheSystemLacks()
    {
        var system = new SystemFonts { Lacks = "AB?" };
        using var set = new FontSet(system);
        Assert.True(set.TryOpen("Installed", 100, false, out int font, out _));
        Assert.False(set.TryMeasure(font, 'A', out _));
        set.AddFallback(FontFile.Load(SyntheticFonts.Cff()));

        Assert.True(Drawn.TryDraw(set, font, 'A', out Drawn fallback));
        Assert.Equal(new GlyphMetrics(50, 70, 10, 70, 65), fallback.Metrics);
        Assert.Equal(50.0 * 70, fallback.Ink);
        Assert.False(set.TryMeasure(font, '?', out _), "nobody has it");
        Assert.False(set.Rasterize(font, 'B', new byte[1]), "short buffer");
        Assert.Equal(7f, Measure(set, font, 'C').Advance); // The system's own glyph wins.
    }

    [Test]
    public void DrawingAgainDoesNotAllocate()
    {
        using var set = new FontSet();
        set.Add("cff", FontFile.Load(SyntheticFonts.Cff()));
        set.Add("ttf", FontFile.Load(SyntheticFonts.TrueType()));
        set.TryOpen("cff", 40, false, out int cff, out _);
        set.TryOpen("ttf", 40, false, out int ttf, out _);
        byte[] pixels = new byte[64 * 64];

        void Draw()
        {
            foreach (char c in "ABCDEFGH")
            {
                Assert.True(set.TryMeasure(cff, c, out _) && set.Rasterize(cff, c, pixels));
                if (c <= 'C')
                {
                    Assert.True(set.TryMeasure(ttf, c, out _) && set.Rasterize(ttf, c, pixels));
                }
            }
        }

        using (NoGcScope.Enter())
        {
            Draw();
            Draw();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Draw();
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    private static GlyphMetrics Measure(FontSet set, int font, int codePoint)
    {
        Assert.True(set.TryMeasure(font, codePoint, out GlyphMetrics m));
        return m;
    }
}
