using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Platform;

namespace RedStrata.Render.GL;

/// <summary>
/// Glyphs of one font family in any size: metrics, and places in a square one-channel atlas that <see cref="HudRenderer"/> owns.
/// </summary>
internal sealed class SmoothFont
{
    public const int AtlasSize = 1024;

    private const int MinPixelSize = 6;
    private const int MaxPixelSize = 256;

    /// <summary>Opened sizes. More are used only while a window with a continuous UI scale is resized.</summary>
    private const int MaxFaces = 32;
    private const int MaxGlyphs = 8192;
    private const int MaxGlyphSide = 512;
    private const int Gap = 1;

    private readonly IFontRasterizer _fonts;
    private readonly string _family;
    private readonly List<Face> _faces = new();
    private readonly LongMap<Glyph> _glyphs = new(256);
    private byte[] _pixels = new byte[4096];

    /// <summary>Changes when all places in the atlas become invalid. A glyph that was never placed has 0.</summary>
    private int _generation = 1;
    private int _shelfX;
    private int _shelfY;
    private int _shelfHeight;

    public SmoothFont(IFontRasterizer fonts, string family)
    {
        _fonts = fonts;
        _family = family;
    }

    /// <summary>One size and weight. <see cref="Baseline"/>: from the top of the line, in pixels.</summary>
    public readonly record struct Face(int PixelSize, bool Bold, bool IsOpen, int Handle, int Baseline);

    /// <summary>Whole pixels, relative to the pen on the baseline, y down. An empty glyph has no width.</summary>
    public struct Glyph
    {
        public short Width;
        public short Height;
        public short Left;
        public short Top;
        public short Advance;
        public short X;
        public short Y;
        public int Generation;

        /// <summary>The font has no such character, or no usable one; this is '?'.</summary>
        public bool IsSubstitute;
    }

    /// <summary>False if the family cannot be opened in this size. A failure is remembered.</summary>
    public bool TryGetFace(float pixelSize, bool bold, out Face face)
    {
        int size = (int)Math.Clamp(MathF.Round(pixelSize), MinPixelSize, MaxPixelSize);
        for (int i = 0; i < _faces.Count; i++)
        {
            face = _faces[i];
            if (face.PixelSize == size && face.Bold == bold)
            {
                return face.IsOpen;
            }
        }

        if (_faces.Count == MaxFaces)
        {
            CloseFaces();
        }

        face = Open(size, bold);
        _faces.Add(face);
        return face.IsOpen;
    }

    public void CloseFaces()
    {
        foreach (Face face in _faces)
        {
            if (face.IsOpen)
            {
                _fonts.Close(face.Handle);
            }
        }

        _faces.Clear();
    }

    /// <summary>The glyph of a character, or the one of '?' if the font has none. Its place may be out of date: see <see cref="IsPlaced"/>.</summary>
    public Glyph Find(in Face face, int codePoint)
    {
        long key = Key(face, codePoint);
        if (_glyphs.TryGetValue(key, out Glyph glyph))
        {
            return glyph;
        }

        if (_glyphs.Count >= MaxGlyphs)
        {
            _glyphs.Clear();
        }

        if (!TryMeasure(face, codePoint, out glyph))
        {
            if (!TryMeasure(face, '?', out glyph))
            {
                glyph = new Glyph { Advance = (short)(face.PixelSize / 2) };
            }

            glyph.IsSubstitute = true;
        }

        _glyphs[key] = glyph;
        return glyph;
    }

    public bool IsPlaced(in Glyph glyph) => glyph.Generation == _generation;

    /// <summary>Finds room in the atlas and draws the glyph. False if the atlas is full.</summary>
    public bool TryPlace(in Face face, int codePoint, ref Glyph glyph, out ReadOnlySpan<byte> pixels)
    {
        pixels = default;
        if (_shelfX + glyph.Width + Gap > AtlasSize)
        {
            _shelfX = 0;
            _shelfY += _shelfHeight;
            _shelfHeight = 0;
        }

        if (_shelfY + glyph.Height + Gap > AtlasSize)
        {
            return false;
        }

        int length = glyph.Width * glyph.Height;
        if (_pixels.Length < length)
        {
            _pixels = new byte[Math.Max(length, _pixels.Length * 2)];
        }

        Span<byte> target = _pixels.AsSpan(0, length);
        target.Clear();
        if (!_fonts.Rasterize(face.Handle, glyph.IsSubstitute ? '?' : codePoint, target))
        {
            target.Clear();
        }

        glyph.X = (short)_shelfX;
        glyph.Y = (short)_shelfY;
        glyph.Generation = _generation;
        _glyphs[Key(face, codePoint)] = glyph;
        _shelfX += glyph.Width + Gap;
        _shelfHeight = Math.Max(_shelfHeight, glyph.Height + Gap);
        pixels = target;
        return true;
    }

    /// <summary>Makes the whole atlas free. The caller has drawn everything that used it.</summary>
    public void Restart()
    {
        _generation++;
        _shelfX = 0;
        _shelfY = 0;
        _shelfHeight = 0;
    }

    private static long Key(in Face face, int codePoint) => ((long)face.PixelSize << 32) | (face.Bold ? 1L << 31 : 0) | (uint)codePoint;

    private static bool IsSane(float metric) => MathF.Abs(metric) <= MaxGlyphSide; // False for NaN.

    private Face Open(int size, bool bold)
    {
        if (!_fonts.TryOpen(_family, size, bold, out int handle, out FontMetrics m))
        {
            return new Face(size, bold, false, 0, 0);
        }

        float descent = MathF.Abs(m.Descent);
        if (!(m.Ascent > 0) || !IsSane(m.Ascent) || !IsSane(descent))
        {
            _fonts.Close(handle);
            return new Face(size, bold, false, 0, 0);
        }

        // Centres the ascent and descent on the line, so the text sits where the 8x8 font has it.
        return new Face(size, bold, true, handle, (int)MathF.Round((size + m.Ascent - descent) / 2));
    }

    private bool TryMeasure(in Face face, int codePoint, out Glyph glyph)
    {
        glyph = default;
        if (!_fonts.TryMeasure(face.Handle, codePoint, out GlyphMetrics m) || m.Width is < 0 or > MaxGlyphSide || m.Height is < 0 or > MaxGlyphSide
            || !IsSane(m.BearingX) || !IsSane(m.BearingY) || !IsSane(m.Advance))
        {
            return false;
        }

        bool empty = m.Width == 0 || m.Height == 0;
        glyph.Width = empty ? (short)0 : (short)m.Width;
        glyph.Height = empty ? (short)0 : (short)m.Height;
        glyph.Left = (short)MathF.Round(m.BearingX);
        glyph.Top = (short)-MathF.Round(m.BearingY);
        glyph.Advance = (short)MathF.Round(m.Advance);
        return true;
    }
}
