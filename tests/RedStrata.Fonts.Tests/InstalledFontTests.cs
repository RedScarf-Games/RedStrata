using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using RedStrata.Assets.Images;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Fonts.Tests;

/// <summary>Checks against the fonts installed on this Windows machine and against GDI. They do nothing elsewhere.</summary>
public sealed class InstalledFontTests
{
    private const string Sample = "Hamburgefonstiv AVATAR 0123456789 (&@?!)";
    private const string Cyrillic = "Съешь ещё этих мягких булок, Ёж";

    private static readonly string Folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    [Test]
    public void AdvancesAndInkAreCloseToGdi()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        foreach (string name in new[] { "DavidCLM-Medium.otf", "MiriamLibre-Regular.otf", "arial.ttf", "segoeui.ttf" })
        {
            string path = Path.Combine(Folder, name);
            if (!File.Exists(path))
            {
                Console.WriteLine($"    {name}: not installed");
                continue;
            }

            FontFile file = FontFile.Load(File.ReadAllBytes(path));
            using var set = new FontSet();
            using var gdi = new Win32FontRasterizer();
            set.Add("f", file);
            Assert.True(set.TryOpen("f", 64, false, out int ours, out FontMetrics m));
            if (!gdi.TryOpen(file.FamilyName, 64, file.IsBold, out int theirs, out FontMetrics g))
            {
                Console.WriteLine($"    {name}: GDI does not know '{file.FamilyName}'");
                continue;
            }

            double ink = 0, gdiInk = 0, worstAdvance = 0, worstInk = 0;
            foreach (char c in Sample + Cyrillic)
            {
                if (c == ' ' || !file.HasGlyph(c))
                {
                    continue;
                }

                Assert.True(Drawn.TryDraw(set, ours, c, out Drawn a), $"{name} {c}");
                Assert.True(Drawn.TryDraw(gdi, theirs, c, out Drawn b), $"{name} {c} in GDI");
                worstAdvance = Math.Max(worstAdvance, Math.Abs(a.Metrics.Advance - b.Metrics.Advance));
                worstInk = Math.Max(worstInk, Math.Abs((a.Ink / b.Ink) - 1));
                // Only plain glyphs: GDI's hinting moves the marks of accented ones (Arial's dots sit 4 px lower at this size).
                if (char.IsAscii(c))
                {
                    Assert.Near(b.Metrics.BearingY, a.Metrics.BearingY, 2, $"{name} {c} top");
                    Assert.Near(b.Metrics.BearingX, a.Metrics.BearingX, 2, $"{name} {c} left");
                }

                ink += a.Ink;
                gdiInk += b.Ink;
            }

            Console.WriteLine($"    {name}: ink {(ink / gdiInk) - 1:+0.00%;-0.00%} (worst glyph {worstInk:0.0%}), worst advance difference {worstAdvance:0.00} px, "
                + $"ascent/descent/line {m.Ascent:0.0}/{m.Descent:0.0}/{m.LineHeight:0.0} (GDI {g.Ascent}/{g.Descent}/{g.LineHeight})");
            Assert.True(worstAdvance <= 1, $"{name}: advance differs by {worstAdvance}");
            Assert.InRange(ink / gdiInk, 0.96, 1.04, name);
        }
    }

    /// <summary>Fonts with glyphs whose left side bearing differs from the left edge of their points.</summary>
    [Test]
    public void LeftBearingsAreThoseOfGdi()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var gdi = new Win32FontRasterizer();
        foreach ((string name, string characters) in new[] { ("symbol.ttf", "abgdpqwSW\u00b1"), ("arialbd.ttf", "A\u00cd\u00ce") })
        {
            string path = Path.Combine(Folder, name);
            if (!File.Exists(path))
            {
                Console.WriteLine($"    {name}: not installed");
                continue;
            }

            FontFile file = FontFile.Load(File.ReadAllBytes(path));
            using var set = new FontSet();
            set.Add("f", file);
            Assert.True(set.TryOpen("f", 200, false, out int ours, out _));
            Assert.True(gdi.TryOpen(file.FamilyName, 200, file.IsBold, out int theirs, out _), name);
            foreach (char c in characters)
            {
                Assert.True(set.TryMeasure(ours, c, out GlyphMetrics a), $"{name} U+{(int)c:X4}");
                Assert.True(gdi.TryMeasure(theirs, c, out GlyphMetrics b), $"{name} U+{(int)c:X4} in GDI");
                Assert.Near(b.BearingX, a.BearingX, 2, $"{name} U+{(int)c:X4} left");
            }
        }

        // The accented capitals of Arial take the metrics of their base letter, so their own 'hmtx' entry does not move them.
        // These are the left edges in font units that GDI reports at the em size; at 200 pixels its hinting moves the accent.
        string arial = Path.Combine(Folder, "arialbd.ttf");
        if (File.Exists(arial))
        {
            FontFile file = FontFile.Load(File.ReadAllBytes(arial));
            using var set = new FontSet();
            set.Add("f", file);
            Assert.True(set.TryOpen("f", 200, false, out int font, out _));
            foreach ((char c, int left) in new[] { ('\u00cc', -10), ('\u00cd', 106), ('\u00ce', -42) })
            {
                Assert.True(set.TryMeasure(font, c, out GlyphMetrics m));
                Assert.Near(Math.Floor(left * 200.0 / file.UnitsPerEm), m.BearingX, 1, $"arialbd U+{(int)c:X4}");
            }
        }

        // GDI's rasterizer cannot be asked for an italic face, so the file's own 'hmtx' is the reference.
        string italic = Path.Combine(Folder, "timesi.ttf");
        if (File.Exists(italic))
        {
            byte[] data = File.ReadAllBytes(italic);
            FontFile file = FontFile.Load(data);
            using var set = new FontSet();
            set.Add("f", file);
            Assert.True(set.TryOpen("f", 200, false, out int font, out _));
            // Only glyphs whose stored left edge differs from the bearing tell the two apart. The others prove nothing, and
            // some have an off-curve point further left than the curve itself reaches.
            int compared = 0;
            for (int c = 0x21; c < 0x600; c++)
            {
                if (file.HasGlyph(c) && IsSimpleAndOffItsBearing(data, file.FindGlyph(c)) && set.TryMeasure(font, c, out GlyphMetrics m) && m.Width > 0)
                {
                    double expected = Math.Floor(Bearing(data, file.FindGlyph(c)) * 200.0 / file.UnitsPerEm);

                    Assert.Near(expected, m.BearingX, 1, $"timesi U+{c:X4}");
                    compared++;
                }
            }

            Assert.True(compared > 0);

            // A composite that takes the metrics of its part: GDI puts it at 150 units, where the part's entry is.
            Assert.True(set.TryMeasure(font, '\u02c2', out GlyphMetrics arrow));
            Assert.Near(Math.Floor(150 * 200.0 / file.UnitsPerEm), arrow.BearingX, 1, "timesi U+02C2");
        }
    }

    /// <summary>The left side bearing of a glyph, read from a single-face file.</summary>
    private static int Bearing(byte[] font, int glyph)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(Table(font, "hhea") + 34));
        int at = Table(font, "hmtx") + (glyph < count ? (glyph * 4) + 2 : (count * 4) + ((glyph - count) * 2));
        return BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(at));
    }

    private static bool IsSimpleAndOffItsBearing(byte[] font, int glyph)
    {
        bool wide = BinaryPrimitives.ReadInt16BigEndian(font.AsSpan(Table(font, "head") + 50)) != 0;
        int loca = Table(font, "loca");
        long start = wide
            ? BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca + (glyph * 4)))
            : BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(loca + (glyph * 2))) * 2;
        long end = wide
            ? BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(loca + (glyph * 4) + 4))
            : BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(loca + (glyph * 2) + 2)) * 2;
        if (start >= end)
        {
            return false;
        }

        ReadOnlySpan<byte> data = font.AsSpan(Table(font, "glyf") + (int)start);
        return BinaryPrimitives.ReadInt16BigEndian(data) >= 0
            && BinaryPrimitives.ReadInt16BigEndian(data[2..]) != Bearing(font, glyph);
    }

    private static int Table(byte[] font, string tag)
    {
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            if (Encoding.Latin1.GetString(font, 12 + (i * 16), 4) == tag)
            {
                return BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(12 + (i * 16) + 8));
            }
        }

        throw new InvalidOperationException(tag);
    }

    [Test(Category = "slow")]
    public void EveryInstalledFontLoadsOrSaysWhy()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        int loaded = 0, faces = 0, glyphs = 0, broken = 0, cff = 0;
        var refused = new List<string>();
        var brokenGlyphs = new List<string>();
        var loadTime = new Stopwatch();
        var drawTime = new Stopwatch();
        string[] files = Directory.GetFiles(Folder)
            .Where(p => Path.GetExtension(p).ToLowerInvariant() is ".otf" or ".ttf" or ".ttc").ToArray();
        foreach (string path in files)
        {
            byte[] data = File.ReadAllBytes(path);
            string name = Path.GetFileName(path);
            int count;
            try
            {
                count = FontFile.CountFaces(data);
            }
            catch (FontFormatException e)
            {
                refused.Add($"{name}: {e.Message}");
                continue;
            }

            for (int face = 0; face < count; face++)
            {
                loadTime.Start();
                bool ok = FontFile.TryLoad(data, out FontFile? file, out string error, face);
                loadTime.Stop();
                if (!ok)
                {
                    refused.Add($"{name}#{face}: {error}");
                    continue;
                }

                faces++;
                cff += name.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                loaded += face == 0 ? 1 : 0;

                // All glyphs that characters of the basic plane lead to, every seventh one of them.
                using var set = new FontSet();
                set.Add("f", file!);
                Assert.True(set.TryOpen("f", 32, false, out int font, out _));
                var pixels = new byte[512 * 512];
                for (int c = 0x21; c < 0x30000; c += c < 0x250 ? 1 : 7)
                {
                    if (!file!.HasGlyph(c))
                    {
                        continue;
                    }

                    drawTime.Start();
                    bool drawn = set.TryMeasure(font, c, out _) && set.Rasterize(font, c, pixels);
                    drawTime.Stop();
                    glyphs++;
                    if (!drawn)
                    {
                        broken++;
                        if (brokenGlyphs.Count < 20)
                        {
                            brokenGlyphs.Add($"{name}#{face} U+{c:X}");
                        }
                    }
                }
            }
        }

        Console.WriteLine($"    {files.Length} files, {loaded} loaded ({faces} faces, {cff} from .otf), {refused.Count} refused");
        refused.ForEach(r => Console.WriteLine("    refused " + r));
        Console.WriteLine($"    {glyphs} glyphs drawn at 32 px, {broken} not drawn: {string.Join(", ", brokenGlyphs)}");
        Console.WriteLine($"    load {loadTime.Elapsed.TotalMilliseconds / Math.Max(faces, 1):0.00} ms per face, "
            + $"draw {drawTime.Elapsed.TotalMicroseconds / Math.Max(glyphs, 1):0.0} us per glyph");
        Assert.True(broken * 1000 <= glyphs, "more than one glyph in a thousand failed");
    }

    [Test(Category = "slow")]
    public void SamplePicture()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var set = new FontSet();
        using var gdi = new Win32FontRasterizer();
        var fonts = new List<string>();
        foreach (string name in new[] { "MiriamLibre-Regular.otf", "DavidCLM-Medium.otf", "segoeui.ttf" })
        {
            string path = Path.Combine(Folder, name);
            if (File.Exists(path))
            {
                FontFile file = FontFile.Load(File.ReadAllBytes(path));
                set.Add(file.FamilyName, file);
                fonts.Add(file.FamilyName);
            }
        }

        const int Column = 1000, Width = Column * 2, Height = 600;
        var rgba = new byte[Width * Height * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = rgba[i + 1] = rgba[i + 2] = 24;
            rgba[i + 3] = 255;
        }

        int y = 10;
        foreach (string family in fonts)
        {
            foreach (int size in new[] { 13, 16, 24, 48 })
            {
                foreach (string text in new[] { Sample, Cyrillic })
                {
                    bool left = DrawLine(rgba, Width, Height, set, family, size, text, 10, y, Column - 10);
                    bool right = DrawLine(rgba, Width, Height, gdi, family, size, text, Column + 10, y, Width);
                    y += left || right ? (size * 5 / 4) + 3 : 0;
                }
            }

            y += 12;
        }

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "RedStrata.slnx")))
        {
            root = root.Parent;
        }

        Assert.True(root is not null, "no repository root");
        string output = Path.Combine(root!.FullName, "artifacts", "sessions", "fonts");
        Directory.CreateDirectory(output);
        using FileStream stream = File.Create(Path.Combine(output, "sample.png"));
        Png.Write(stream, Width, Height, rgba);
    }

    /// <summary>Lays text out as the HUD does. A line the font cannot show completely is left out.</summary>
    private static bool DrawLine(byte[] rgba, int width, int height, IFontRasterizer fonts, string family, int size, string text,
        int x, int y, int right)
    {
        if (!fonts.TryOpen(family, size, false, out int font, out FontMetrics m))
        {
            return false;
        }

        // GDI would take missing characters from other fonts, so ask the file which lines it has.
        if (text == Cyrillic && family != "Segoe UI")
        {
            fonts.Close(font);
            return false;
        }

        int pen = x;
        int baseline = y + (int)MathF.Round((size + m.Ascent - m.Descent) / 2);
        foreach (char c in text)
        {
            if (!Drawn.TryDraw(fonts, font, c, out Drawn glyph))
            {
                continue;
            }

            int left = pen + (int)MathF.Round(glyph.Metrics.BearingX), top = baseline - (int)MathF.Round(glyph.Metrics.BearingY);
            for (int row = 0; row < glyph.Metrics.Height; row++)
            {
                for (int column = 0; column < glyph.Metrics.Width; column++)
                {
                    int px = left + column, py = top + row;
                    if (px >= 0 && px < right && px < width && py >= 0 && py < height)
                    {
                        int at = ((py * width) + px) * 4;
                        int value = rgba[at] + ((240 - rgba[at]) * glyph.At(column, row) / 255);
                        rgba[at] = rgba[at + 1] = rgba[at + 2] = (byte)value;
                    }
                }
            }

            pen += (int)MathF.Round(glyph.Metrics.Advance);
        }

        fonts.Close(font);
        return true;
    }
}
