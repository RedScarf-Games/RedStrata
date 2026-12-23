using System;

namespace RedStrata.Platform;

/// <summary>Vertical metrics of an opened font, in pixels.</summary>
public readonly record struct FontMetrics(float Ascent, float Descent, float LineHeight);

/// <summary>Bitmap size, placement and advance of one glyph, in pixels.</summary>
public readonly record struct GlyphMetrics(int Width, int Height, float BearingX, float BearingY, float Advance);

/// <summary>Turns system fonts into 8-bit coverage bitmaps.</summary>
public interface IFontRasterizer : IDisposable
{
    /// <summary>Opens a font by family name. The handle stays valid until <see cref="Close"/>.</summary>
    bool TryOpen(string family, float pixelSize, bool bold, out int font, out FontMetrics metrics);

    /// <summary>Gets the metrics of a glyph. False if it cannot be produced.</summary>
    bool TryMeasure(int font, int codePoint, out GlyphMetrics m);

    /// <summary>Writes Width x Height coverage bytes (0 to 255, rows top first, tightly packed).</summary>
    bool Rasterize(int font, int codePoint, Span<byte> alpha8);

    /// <summary>Releases a font handle.</summary>
    void Close(int font);
}
