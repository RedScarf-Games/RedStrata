using System;
using System.Diagnostics;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

public sealed class HostileTests
{
    private static readonly int[] CodePoints = [.. "ABCDEFGHIKx?", (char)0xFFFF, SyntheticFonts.Smiley];

    [Test]
    public void GlyphsThatRecurseOrExplodeAreRefusedQuickly()
    {
        var watch = Stopwatch.StartNew();
        using var set = new FontSet();
        set.Add("cff", FontFile.Load(SyntheticFonts.Cff()));
        set.Add("ttf", FontFile.Load(SyntheticFonts.TrueType()));
        Assert.True(set.TryOpen("cff", 100, false, out int cff, out _));
        Assert.True(set.TryOpen("ttf", 100, false, out int ttf, out _));
        foreach (int codePoint in new[] { SyntheticFonts.Recursive, SyntheticFonts.Exponential })
        {
            Assert.False(set.TryMeasure(cff, codePoint, out _), "charstring");
            Assert.False(set.Rasterize(cff, codePoint, new byte[16]));
        }

        foreach (int codePoint in new[] { SyntheticFonts.SelfReference, SyntheticFonts.ManyComponents, SyntheticFonts.HugeContourCount })
        {
            Assert.False(set.TryMeasure(ttf, codePoint, out _), "composite");
        }

        Assert.True(set.TryMeasure(cff, SyntheticFonts.Box, out GlyphMetrics box), "the font still works");
        Assert.False(set.Rasterize(cff, SyntheticFonts.Box, new byte[(box.Width * box.Height) - 1]), "short buffer");
        Assert.True(watch.Elapsed.TotalSeconds < 2);
    }

    [Test]
    public void EveryTruncationLoadsOrIsRefused()
    {
        foreach (byte[] font in new[] { SyntheticFonts.Cff(), SyntheticFonts.Cff(cid: true), SyntheticFonts.TrueType(), SyntheticFonts.Collection() })
        {
            for (int length = 0; length < font.Length; length++)
            {
                Try(font.AsSpan(0, length).ToArray());
            }
        }
    }

    [Test]
    public void FlippedBytesNeverEscape()
    {
        var watch = Stopwatch.StartNew();
        uint state = 0x9E3779B9;
        uint Next()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        byte[][] fonts = [SyntheticFonts.Cff(), SyntheticFonts.Cff(cid: true), SyntheticFonts.TrueType(), SyntheticFonts.Collection()];
        for (int round = 0; round < 1500; round++)
        {
            byte[] font = (byte[])fonts[round % fonts.Length].Clone();
            int flips = 1 + (int)(Next() % 6);
            for (int i = 0; i < flips; i++)
            {
                int at = (int)(Next() % (uint)font.Length);
                font[at] = (round & 4) == 0 ? (byte)Next() : (byte)(font[at] ^ (1 << (int)(Next() % 8)));
            }

            Try(font);
        }

        Assert.True(watch.Elapsed.TotalSeconds < 60, $"took {watch.Elapsed}");
    }

    /// <summary>Loads and draws; anything thrown but the refusal of Load fails the test.</summary>
    private static void Try(byte[] data)
    {
        for (int face = 0; face < 2; face++)
        {
            if (!FontFile.TryLoad(data, out FontFile? file, out string error, face))
            {
                Assert.True(error.Length > 0);
                continue;
            }

            using var set = new FontSet();
            set.Add("f", file);
            Assert.True(set.TryOpen("f", 64, false, out int font, out _));
            foreach (int codePoint in CodePoints)
            {
                Drawn.TryDraw(set, font, codePoint, out _);
            }
        }
    }
}
