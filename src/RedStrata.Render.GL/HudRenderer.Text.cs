using System;
using System.Text;
using RedStrata.Platform;

namespace RedStrata.Render.GL;

public sealed unsafe partial class HudRenderer
{
    /// <summary>Distance between the tops of two lines, relative to the text size.</summary>
    private const float LineSpacing = 1.25f;
    private const float SmoothLayer = -2f;

    private SmoothFont? _smooth;
    private uint _glyphTexture;

    /// <summary>
    /// Chooses the font of <see cref="DrawText(ReadOnlySpan{char}, float, float, float, uint, bool)"/>. Null, or a family that cannot be opened:
    /// the built-in 8x8 font. The caller owns <paramref name="fonts"/> and calls this with null before
    /// disposing it, if the HUD is still used. Disposing the HUD does not close what it opened in <paramref name="fonts"/>, because that may be
    /// gone already; call this with null first if other users keep <paramref name="fonts"/>.
    /// </summary>
    public void SetFont(IFontRasterizer? fonts, string family = "Segoe UI")
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(family);
        _smooth?.CloseFaces();
        _smooth = null;
        if (fonts is null)
        {
            return;
        }

        // A new font starts with an empty atlas, so nothing in the batch may still need the old one.
        Flush();
        _smooth = new SmoothFont(fonts, family);
        if (_glyphTexture == 0)
        {
            _glyphTexture = CreateAlphaTexture(SmoothFont.AtlasSize, SmoothFont.AtlasSize, null);
        }
    }

    /// <summary>
    /// Appends text in a colour 0xAARRGGBB. <paramref name="y"/> is the top of a line that is <paramref name="pixelSize"/> high; the baseline is
    /// at about 7/8 of it in both fonts. '\n' starts a new line. The 8x8 font is drawn in the nearest whole multiple of 8 pixels and has no
    /// bold; a smooth font at up to 256 pixels.
    /// </summary>
    public void DrawText(ReadOnlySpan<char> text, float x, float y, float pixelSize, uint argb, bool bold)
    {
        ThrowIfDisposed();
        if (!IsDrawable(pixelSize) || argb >> 24 == 0)
        {
            return;
        }

        SmoothFont? smooth = _smooth;
        SmoothFont.Face face = default;
        bool isSmooth = smooth is not null && smooth.TryGetFace(pixelSize, bold, out face);
        float r = ((argb >> 16) & 255) / 255f, g = ((argb >> 8) & 255) / 255f, b = (argb & 255) / 255f, a = (argb >> 24) / 255f;
        while (true)
        {
            int end = text.IndexOf('\n');
            ReadOnlySpan<char> line = end < 0 ? text : text[..end];
            if (isSmooth)
            {
                DrawSmooth(smooth!, face, line, x, y, r, g, b, a);
            }
            else
            {
                DrawBlocky(line, x, y, pixelSize, r, g, b, a);
            }

            if (end < 0)
            {
                return;
            }

            text = text[(end + 1)..];
            y += pixelSize * LineSpacing;
        }
    }

    /// <summary>Width of the widest line in pixels, for <see cref="DrawText(ReadOnlySpan{char}, float, float, float, uint, bool)"/>.</summary>
    public float MeasureText(ReadOnlySpan<char> text, float pixelSize, bool bold)
    {
        ThrowIfDisposed();
        if (!IsDrawable(pixelSize))
        {
            return 0;
        }

        SmoothFont? smooth = _smooth;
        SmoothFont.Face face = default;
        bool isSmooth = smooth is not null && smooth.TryGetFace(pixelSize, bold, out face);
        float advance = 8f * BlockyScale(pixelSize), widest = 0, width = 0;
        while (!text.IsEmpty)
        {
            Rune.DecodeFromUtf16(text, out Rune rune, out int length);
            text = text[length..];
            if (rune.Value == '\n')
            {
                width = 0;
                continue;
            }

            width += isSmooth ? smooth!.Find(face, rune.Value).Advance : advance;
            widest = Math.Max(widest, width);
        }

        return widest;
    }

    private static bool IsDrawable(float pixelSize) => pixelSize > 0 && float.IsFinite(pixelSize);

    private static float BlockyScale(float pixelSize) => Math.Max(1f, MathF.Round(pixelSize / 8f));

    private void DrawBlocky(ReadOnlySpan<char> line, float x, float y, float pixelSize, float r, float g, float b, float a)
    {
        float size = 8f * BlockyScale(pixelSize);
        x = MathF.Round(x);
        y = MathF.Round(y + ((pixelSize - size) * 0.5f));
        while (!line.IsEmpty)
        {
            Rune.DecodeFromUtf16(line, out Rune rune, out int length);
            line = line[length..];
            if (rune.Value != ' ')
            {
                HudVertices.GlyphUv(rune.IsBmp ? (char)rune.Value : '?', out float u0, out float v0, out float u1, out float v1);
                Append(x, y, size, size, u0, v0, u1, v1, r, g, b, a);
            }

            x += size;
        }
    }

    private void DrawSmooth(SmoothFont font, in SmoothFont.Face face, ReadOnlySpan<char> line, float x, float y,
        float r, float g, float b, float a)
    {
        const float texel = 1f / SmoothFont.AtlasSize;
        float pen = MathF.Round(x);
        float baseline = MathF.Round(y) + face.Baseline;
        while (!line.IsEmpty)
        {
            Rune.DecodeFromUtf16(line, out Rune rune, out int length);
            line = line[length..];
            SmoothFont.Glyph glyph = font.Find(face, rune.Value);
            if (glyph.Width > 0 && Place(font, face, rune.Value, ref glyph))
            {
                Append(pen + glyph.Left, baseline + glyph.Top, glyph.Width, glyph.Height, glyph.X * texel, glyph.Y * texel,
                    (glyph.X + glyph.Width) * texel, (glyph.Y + glyph.Height) * texel, r, g, b, a, SmoothLayer);
            }

            pen += glyph.Advance;
        }
    }

    /// <summary>Makes sure the glyph is in the atlas. When the atlas is full, the batch is drawn and the atlas starts again.</summary>
    private bool Place(SmoothFont font, in SmoothFont.Face face, int codePoint, ref SmoothFont.Glyph glyph)
    {
        if (font.IsPlaced(glyph))
        {
            return true;
        }

        if (!font.TryPlace(face, codePoint, ref glyph, out ReadOnlySpan<byte> pixels))
        {
            Flush();
            font.Restart();
            if (!font.TryPlace(face, codePoint, ref glyph, out pixels))
            {
                return false;
            }
        }

        _gl.ActiveTexture(GlConst.Texture0);
        _gl.BindTexture(GlConst.Texture2D, _glyphTexture);
        _gl.PixelStorei(GL_UNPACK_ALIGNMENT, 1);
        fixed (byte* p = pixels)
        {
            _gl.TexSubImage2D(GlConst.Texture2D, 0, glyph.X, glyph.Y, glyph.Width, glyph.Height, GlConst.Red, GlConst.UnsignedByte, p);
        }

        return true;
    }
}
