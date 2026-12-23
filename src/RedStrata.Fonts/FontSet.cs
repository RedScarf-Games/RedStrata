using System;
using System.Collections.Generic;
using RedStrata.Platform;

namespace RedStrata.Fonts;

/// <summary>
/// The fonts of a game under names that the game chooses, as an <see cref="IFontRasterizer"/>. Sizes are the em height in
/// pixels. Up to 48 pixels the glyphs are stretched vertically by a few percent so that the x-height falls on a whole
/// pixel. Text is laid out one character after another: no kerning, shaping or right-to-left order. Not thread-safe.
/// </summary>
public sealed class FontSet : IFontRasterizer
{
    /// <summary>Largest size whose x-height is put on a whole pixel.</summary>
    private const int MaxAlignedSize = 48;

    /// <summary>Largest vertical stretch for that. Sizes that would need more are left as they are.</summary>
    private const double MaxStretch = 0.08;

    private readonly IFontRasterizer? _system;
    private readonly Dictionary<string, Family> _families = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FontFile> _fallbacks = new();
    private readonly Dictionary<int, OpenFont> _open = new();
    private readonly GlyphScratch _scratch = new();
    private readonly GlyphShape _shape = new();

    /// <summary>The glyph that <see cref="_shape"/> holds, because callers measure and then rasterize the same one.</summary>
    private int _builtFont;
    private int _builtCodePoint;
    private GlyphMetrics _builtMetrics;
    private int _nextHandle = 1;
    private bool _disposed;

    /// <param name="system">Opens the families that were not added. The caller keeps owning it.</param>
    public FontSet(IFontRasterizer? system = null) => _system = system;

    /// <summary>Adds a family. Without <paramref name="bold"/>, bold text uses the regular font.</summary>
    /// <exception cref="ArgumentException">The name is taken.</exception>
    public void Add(string family, FontFile regular, FontFile? bold = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(family);
        ArgumentNullException.ThrowIfNull(regular);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_families.TryAdd(family, new Family(regular, bold ?? regular)))
        {
            throw new ArgumentException($"The family '{family}' was added already.", nameof(family));
        }
    }

    /// <summary>
    /// Adds a font for characters that a family lacks. Fallbacks are tried in the order they were added. For a family of
    /// the system rasterizer they are used only where that rasterizer reports that it has no glyph. The Win32 rasterizer
    /// does not: it takes missing characters from other installed fonts or draws a replacement character, so there the
    /// fallbacks of this set are not reached.
    /// </summary>
    public void AddFallback(FontFile font)
    {
        ArgumentNullException.ThrowIfNull(font);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _fallbacks.Add(font);
        _builtFont = 0;
    }

    public bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(family);
        ObjectDisposedException.ThrowIf(_disposed, this);
        font = 0;
        metrics = default;
        if (!_families.TryGetValue(family, out Family found))
        {
            if (_system is null || !_system.TryOpen(family, pixelSize, bold, out int handle, out metrics))
            {
                return false;
            }

            font = _nextHandle++;
            _open.Add(font, new OpenFont(null, pixelSize, handle));
            return true;
        }

        if (!(pixelSize >= FontLimits.MinPixelSize && pixelSize <= FontLimits.MaxPixelSize))
        {
            return false;
        }

        FontFile file = bold ? found.Bold : found.Regular;
        double scale = VerticalScale(file, pixelSize);
        metrics = new FontMetrics(
            (float)(file.Ascender * scale),
            (float)(-file.Descender * scale),
            (float)((file.Ascender - file.Descender + file.LineGap) * scale));
        font = _nextHandle++;
        _open.Add(font, new OpenFont(file, pixelSize, 0));
        return true;
    }

    public bool TryMeasure(int font, int codePoint, out GlyphMetrics m)
    {
        m = default;
        if (!_open.TryGetValue(font, out OpenFont open))
        {
            return false;
        }

        if (open.File is null)
        {
            if (_system!.TryMeasure(open.SystemHandle, codePoint, out m))
            {
                return true;
            }
        }

        if (!TryBuild(font, open, codePoint))
        {
            return false;
        }

        m = _builtMetrics;
        return true;
    }

    public bool Rasterize(int font, int codePoint, Span<byte> alpha8)
    {
        if (!_open.TryGetValue(font, out OpenFont open))
        {
            return false;
        }

        if (open.File is null)
        {
            if (_system!.Rasterize(open.SystemHandle, codePoint, alpha8))
            {
                return true;
            }

            if (_system.TryMeasure(open.SystemHandle, codePoint, out _))
            {
                return false; // The system has the glyph, so the failure is not for a fallback to mend.
            }
        }

        if (!TryBuild(font, open, codePoint) || alpha8.Length < _shape.Width * _shape.Height)
        {
            return false;
        }

        _shape.Fill(alpha8);
        return true;
    }

    public void Close(int font)
    {
        if (_open.Remove(font, out OpenFont open))
        {
            if (open.File is null)
            {
                _system!.Close(open.SystemHandle);
            }

            if (_builtFont == font)
            {
                _builtFont = 0;
            }
        }
    }

    /// <summary>Closes the handles, those of the system rasterizer too, but does not dispose that rasterizer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (OpenFont open in _open.Values)
        {
            if (open.File is null)
            {
                _system!.Close(open.SystemHandle);
            }
        }

        _open.Clear();
        _families.Clear();
        _fallbacks.Clear();
        _builtFont = 0;
    }

    private static double VerticalScale(FontFile file, float pixelSize)
    {
        double scale = (double)pixelSize / file.UnitsPerEm;
        double height = file.XHeight * scale;
        if (pixelSize <= MaxAlignedSize && height > 0)
        {
            double stretch = Math.Round(height, MidpointRounding.AwayFromZero) / height;
            if (Math.Abs(stretch - 1) <= MaxStretch)
            {
                return scale * stretch;
            }
        }

        return scale;
    }

    private bool TryBuild(int font, in OpenFont open, int codePoint)
    {
        if (_builtFont == font && _builtCodePoint == codePoint)
        {
            return true;
        }

        _builtFont = 0;
        bool built = open.File is not null && TryBuild(open.File, open.PixelSize, codePoint);

        // The system rasterizer may have opened a size that this set does not draw.
        bool drawable = open.PixelSize >= FontLimits.MinPixelSize && open.PixelSize <= FontLimits.MaxPixelSize;
        for (int i = 0; !built && drawable && i < _fallbacks.Count; i++)
        {
            built = TryBuild(_fallbacks[i], open.PixelSize, codePoint);
        }

        if (built)
        {
            _builtFont = font;
            _builtCodePoint = codePoint;
        }

        return built;
    }

    private bool TryBuild(FontFile file, float pixelSize, int codePoint)
    {
        int glyph = file.FindGlyph(codePoint);
        double scale = (double)pixelSize / file.UnitsPerEm;
        if (glyph == 0 || !file.TryReadOutline(glyph, _scratch) || !_shape.Build(_scratch.Path, scale, VerticalScale(file, pixelSize)))
        {
            return false;
        }

        _builtMetrics = new GlyphMetrics(_shape.Width, _shape.Height, _shape.Left, -_shape.Top, (float)(file.Advance(glyph) * scale));
        return true;
    }

    private readonly record struct Family(FontFile Regular, FontFile Bold);

    /// <summary>A handle: a font of this set, or of the system rasterizer if <see cref="File"/> is null.</summary>
    private readonly record struct OpenFont(FontFile? File, float PixelSize, int SystemHandle);
}
