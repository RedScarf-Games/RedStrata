using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>
/// Rasterizes installed TrueType and OpenType fonts through GDI (8-bit coverage, whole-pixel metrics).
/// Glyphs are hinted at eight times the horizontal resolution and then averaged. Plain GDI hinting rounds vertical stems to whole pixels,
/// which at 13 to 16 pixels makes digits (2 pixels) look bolder than letters (1.5 pixels); horizontal stems stay sharp either way.
/// <see cref="GlyphMetrics.BearingY"/> is the distance from the baseline up to the top bitmap row.
/// Glyphs the family lacks come from common system fonts, then from a replacement character.
/// Code points above U+FFFF always use the replacement character. Not thread-safe.
/// </summary>
public sealed class Win32FontRasterizer : IFontRasterizer
{
    /// <summary>Largest accepted em height; bounds the size of every glyph bitmap.</summary>
    internal const int MaxPixelSize = 512;

    /// <summary>Horizontal samples per pixel.</summary>
    internal const int Oversample = 8;

    /// <summary>GDI's coverage value for a fully covered sample.</summary>
    private const int FullSample = 64;

    private const int MaxGlyphSide = MaxPixelSize * 8;
    private const long MaxGlyphBytes = 64L << 20;

    /// <summary>Largest em height whose stems are aligned to pixels; above it stems span several pixels and alignment is not visible.</summary>
    private const int MaxAlignedSize = 48;
    private const char ReplacementCharacter = '\uFFFD';

    /// <summary>Tried in order when the requested family has no glyph. Families that are not installed are skipped.</summary>
    private static readonly string[] FallbackFamilies =
    [
        "Segoe UI", "Segoe UI Symbol", "Microsoft YaHei UI", "Yu Gothic UI", "Malgun Gothic", "Nirmala UI", "Leelawadee UI", "Arial",
    ];

    private readonly Dictionary<int, OpenFont> _fonts = new Dictionary<int, OpenFont>();
    private byte[] _samples = [];
    private byte[] _coverage = [];
    private int _builtFont;
    private int _builtCodePoint;
    private GlyphMetrics _builtMetrics;
    private nint _hdc;
    private nint _originalFont;
    private nint _selected;
    private int _nextId = 1;
    private bool _disposed;

    /// <summary>One opened font: the family's own GDI font, then fallback fonts created on first need.</summary>
    private sealed class OpenFont(nint primary, int height, bool bold)
    {
        public readonly nint Primary = primary;
        public readonly int Height = height;
        public readonly bool Bold = bold;
        public readonly nint[] Fallbacks = new nint[FallbackFamilies.Length];

        /// <summary>Number of leading <see cref="Fallbacks"/> entries already resolved (0 marks a missing family).</summary>
        public int FallbacksReady;
    }

    /// <inheritdoc/>
    public bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(family);
        ObjectDisposedException.ThrowIf(_disposed, this);
        font = 0;
        metrics = default;
        if (!OperatingSystem.IsWindows() || !(pixelSize >= 1 && pixelSize <= MaxPixelSize) || !EnsureDc())
        {
            return false;
        }

        int height = (int)MathF.Round(pixelSize);
        nint handle = CreateInstalledFont(family, height, bold);
        if (handle == 0)
        {
            return false;
        }

        if (!TryReadMetrics(handle, out metrics))
        {
            DeleteFont(handle);
            return false;
        }

        font = _nextId++;
        _fonts.Add(font, new OpenFont(handle, height, bold));
        return true;
    }

    /// <inheritdoc/>
    public bool TryMeasure(int font, int codePoint, out GlyphMetrics m)
    {
        bool built = TryBuild(font, codePoint);
        m = built ? _builtMetrics : default;
        return built;
    }

    /// <inheritdoc/>
    public bool Rasterize(int font, int codePoint, Span<byte> alpha8)
    {
        if (!TryBuild(font, codePoint))
        {
            return false;
        }

        int pixels = _builtMetrics.Width * _builtMetrics.Height;
        if (alpha8.Length < pixels)
        {
            return false;
        }

        _coverage.AsSpan(0, pixels).CopyTo(alpha8);
        return true;
    }

    /// <inheritdoc/>
    public void Close(int font)
    {
        if (_fonts.Remove(font, out OpenFont? open))
        {
            Release(open);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (OpenFont open in _fonts.Values)
        {
            Release(open);
        }

        _fonts.Clear();
        if (_hdc != 0)
        {
            Deselect();
            GdiFonts.DeleteDC(_hdc);
            _hdc = 0;
        }
    }

    /// <summary>Averages oversampled GDI rows (0 to 64, padded to 4 bytes) into tightly packed 0 to 255 pixels.</summary>
    /// <param name="source">Oversampled rows.</param>
    /// <param name="samples">Samples per row.</param>
    /// <param name="lead">Empty samples between the left edge of the first pixel and the first sample.</param>
    /// <param name="width">Pixels per output row.</param>
    /// <param name="height">Number of rows.</param>
    /// <param name="target">Receives width x height bytes.</param>
    internal static void AverageCoverage(ReadOnlySpan<byte> source, int samples, int lead, int width, int height, Span<byte> target)
    {
        const int Full = FullSample * Oversample;
        int stride = Stride(samples);
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = source.Slice(y * stride, samples);
            Span<byte> to = target.Slice(y * width, width);
            for (int x = 0; x < width; x++)
            {
                to[x] = (byte)((PixelSum(row, x * Oversample - lead) * 255 + Full / 2) / Full);
            }
        }
    }

    /// <summary>
    /// Chooses how far to move a glyph (in samples, at most half a pixel) so that its vertical stems fall on whole pixels. A stem that straddles
    /// two pixels looks faint and wide. The sum of squared pixel coverage is highest when stems are aligned; small gains do not move the glyph.
    /// </summary>
    internal static int AlignStems(ReadOnlySpan<byte> source, int samples, int height, int origin)
    {
        ReadOnlySpan<sbyte> shifts = [0, 1, -1, 2, -2, 3, -3, 4];
        int stride = Stride(samples);
        int bestShift = 0;
        long best = -1;
        foreach (int shift in shifts)
        {
            int lead = Lead(origin + shift);
            long sharpness = 0;
            for (int y = 0; y < height; y++)
            {
                ReadOnlySpan<byte> row = source.Slice(y * stride, samples);
                for (int start = -lead; start < samples; start += Oversample)
                {
                    long sum = PixelSum(row, start);
                    sharpness += sum * sum;
                }
            }

            if (best < 0 || sharpness * 50 > best * 51)
            {
                best = sharpness;
                bestShift = shift;
            }
        }

        return bestShift;
    }

    private static int PixelSum(ReadOnlySpan<byte> row, int start)
    {
        int end = Math.Min(start + Oversample, row.Length);
        int sum = 0;
        for (int i = Math.Max(start, 0); i < end; i++)
        {
            sum += Math.Min((int)row[i], FullSample);
        }

        return sum;
    }

    /// <summary>Samples between the pixel edge at or left of a position and the position itself (0 to 7, also for negative positions).</summary>
    private static int Lead(int position) => position & (Oversample - 1);

    /// <summary>True for code points that can stand for a visible or blank character.</summary>
    internal static bool IsRenderable(int codePoint) =>
        codePoint >= 0x20 && codePoint <= 0x10FFFF && (codePoint < 0x7F || codePoint > 0x9F) && (codePoint < 0xD800 || codePoint > 0xDFFF);

    private static int Stride(int width) => (width + 3) & ~3;

    /// <summary>Selects the first font that has the character, or the first with a replacement character.</summary>
    private bool TrySelectGlyph(int font, int codePoint, out ushort glyph)
    {
        glyph = 0;
        if (_disposed || !IsRenderable(codePoint) || !_fonts.TryGetValue(font, out OpenFont? open))
        {
            return false;
        }

        if (codePoint <= 0xFFFF && TrySelectCharacter(open, (char)codePoint, out glyph))
        {
            return true;
        }

        if (TrySelectCharacter(open, ReplacementCharacter, out glyph) || TrySelectCharacter(open, '?', out glyph))
        {
            return true;
        }

        // Glyph 0 is the font's own "not defined" box.
        glyph = 0;
        return Select(open.Primary);
    }

    private bool TrySelectCharacter(OpenFont open, char character, out ushort glyph)
    {
        if (TryFindGlyph(open.Primary, character, out glyph))
        {
            return true;
        }

        for (int i = 0; i < FallbackFamilies.Length; i++)
        {
            if (i >= open.FallbacksReady)
            {
                open.Fallbacks[i] = CreateInstalledFont(FallbackFamilies[i], open.Height, open.Bold);
                open.FallbacksReady = i + 1;
            }

            if (open.Fallbacks[i] != 0 && TryFindGlyph(open.Fallbacks[i], character, out glyph))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Selects the font and looks the character up in it.</summary>
    private unsafe bool TryFindGlyph(nint handle, char character, out ushort glyph)
    {
        ushort index = GdiFonts.MissingGlyph;
        bool found = Select(handle)
            && GdiFonts.GetGlyphIndicesW(_hdc, &character, 1, &index, GdiFonts.GgiMarkNonexistingGlyphs) != GdiFonts.GdiError
            && index != GdiFonts.MissingGlyph;
        glyph = index;
        return found;
    }

    /// <summary>
    /// Builds metrics and coverage of a glyph in <see cref="_builtMetrics"/> and <see cref="_coverage"/>.
    /// The last glyph is kept, because callers measure and then rasterize the same one.
    /// </summary>
    private bool TryBuild(int font, int codePoint)
    {
        if (_builtFont != 0 && _builtFont == font && _builtCodePoint == codePoint && _fonts.ContainsKey(font))
        {
            return true;
        }

        _builtFont = 0;
        if (!TrySelectGlyph(font, codePoint, out ushort glyph) || !TryRender(glyph, _fonts[font].Height <= MaxAlignedSize))
        {
            return false;
        }

        _builtFont = font;
        _builtCodePoint = codePoint;
        return true;
    }

    /// <summary>Renders a glyph of the selected font.</summary>
    private unsafe bool TryRender(ushort glyph, bool align)
    {
        const uint Format = GdiFonts.GgoGray8Bitmap | GdiFonts.GgoGlyphIndex;
        var stretch = new MAT2 { M11 = Oversample * GdiFonts.FixedOne, M22 = GdiFonts.FixedOne };
        var raw = default(GLYPHMETRICS);
        uint bytes = GdiFonts.GetGlyphOutlineW(_hdc, glyph, Format, &raw, 0, null, &stretch);
        if (bytes == GdiFonts.GdiError)
        {
            return false;
        }

        int advance = (raw.CellIncX + Oversample / 2) / Oversample;
        if (bytes == 0)
        {
            // Blank glyphs report a 1x1 box and no bitmap.
            _builtMetrics = new GlyphMetrics(0, 0, 0, 0, advance);
            return true;
        }

        if (raw.BlackBoxX > MaxGlyphSide * Oversample || raw.BlackBoxY > MaxGlyphSide || bytes > MaxGlyphBytes)
        {
            return false;
        }

        int samples = (int)raw.BlackBoxX;
        int height = (int)raw.BlackBoxY;
        if (bytes < (long)Stride(samples) * height)
        {
            return false;
        }

        Grow(ref _samples, (int)bytes);
        fixed (byte* buffer = _samples)
        {
            uint written = GdiFonts.GetGlyphOutlineW(_hdc, glyph, Format, &raw, bytes, buffer, &stretch);
            if (written == GdiFonts.GdiError || written == 0)
            {
                return false;
            }
        }

        int origin = raw.Origin.X;
        if (align)
        {
            origin += AlignStems(_samples, samples, height, origin);
        }

        int lead = Lead(origin);
        int width = (lead + samples + Oversample - 1) / Oversample;
        Grow(ref _coverage, width * height);
        AverageCoverage(_samples, samples, lead, width, height, _coverage);
        _builtMetrics = new GlyphMetrics(width, height, (origin - lead) / Oversample, raw.Origin.Y, advance);
        return true;
    }

    private static void Grow(ref byte[] buffer, int size)
    {
        if (buffer.Length < size)
        {
            buffer = new byte[Math.Max(size, 4096)];
        }
    }

    private unsafe bool TryReadMetrics(nint handle, out FontMetrics metrics)
    {
        var tm = default(TEXTMETRICW);
        if (!Select(handle) || GdiFonts.GetTextMetricsW(_hdc, &tm) == 0)
        {
            metrics = default;
            return false;
        }

        metrics = new FontMetrics(tm.Ascent, tm.Descent, tm.Height + tm.ExternalLeading);
        return true;
    }

    /// <summary>Creates a GDI font, or returns 0 if the family is not installed (GDI itself would substitute another one).</summary>
    private unsafe nint CreateInstalledFont(string family, int height, bool bold)
    {
        if (family.Length == 0 || family.Length >= LOGFONTW.FaceNameChars || family.Contains('\0'))
        {
            return 0;
        }

        var font = new LOGFONTW { CharSet = GdiFonts.DefaultCharset };
        family.CopyTo(new Span<char>(font.FaceName, LOGFONTW.FaceNameChars));
        int matches = 0;
        GdiFonts.EnumFontFamiliesExW(_hdc, &font, &CountFamily, (nint)(&matches), 0);
        if (matches == 0)
        {
            return 0;
        }

        // A negative height selects the em height instead of the cell height.
        font.Height = -height;
        font.Weight = bold ? GdiFonts.WeightBold : GdiFonts.WeightNormal;
        font.OutPrecision = GdiFonts.OutTtOnlyPrecis;
        font.Quality = GdiFonts.AntialiasedQuality;
        return GdiFonts.CreateFontIndirectW(&font);
    }

    [UnmanagedCallersOnly]
    private static unsafe int CountFamily(nint font, nint metrics, uint type, nint counter)
    {
        *(int*)counter = 1;
        return 0;
    }

    private bool EnsureDc()
    {
        if (_hdc == 0)
        {
            _hdc = GdiFonts.CreateCompatibleDC(0);
        }

        return _hdc != 0;
    }

    private bool Select(nint handle)
    {
        if (_selected == handle)
        {
            return true;
        }

        nint previous = GdiFonts.SelectObject(_hdc, handle);
        if (previous == 0)
        {
            return false;
        }

        if (_originalFont == 0)
        {
            _originalFont = previous;
        }

        _selected = handle;
        return true;
    }

    /// <summary>Puts the DC's own font back; GDI cannot delete a selected font.</summary>
    private void Deselect()
    {
        if (_selected != 0)
        {
            GdiFonts.SelectObject(_hdc, _originalFont);
            _selected = 0;
        }
    }

    private void Release(OpenFont open)
    {
        DeleteFont(open.Primary);
        for (int i = 0; i < open.FallbacksReady; i++)
        {
            if (open.Fallbacks[i] != 0)
            {
                DeleteFont(open.Fallbacks[i]);
            }
        }
    }

    private void DeleteFont(nint handle)
    {
        if (_selected == handle)
        {
            Deselect();
        }

        GdiFonts.DeleteObject(handle);
    }
}
