using System;
using System.Text;

namespace RedStrata.UI;

public sealed partial class UiContext
{
    /// <summary>Distance between the tops of two lines, relative to the text size. The same as in <c>HudRenderer.DrawText</c>.</summary>
    private const float LineSpacing = 1.25f;
    private const uint White = 0xffffffff;

    /// <summary>A flat rectangle.</summary>
    public void Rect(float x, float y, float w, float h, uint color) => PixelRect(PixelX(x), PixelY(y), w * Scale, h * Scale, color);

    /// <summary>Background of a window or a group of widgets.</summary>
    public void Panel(float x, float y, float w, float h) => Box(Theme.PanelSprite, x, y, w, h, Theme.Panel);

    /// <summary>Darkens or tints the whole window, also outside the safe area. Null: the theme's colour.</summary>
    public void Shade(uint? color = null) => PixelRect(0, 0, _pixelWidth, _pixelHeight, color ?? Theme.Shade);

    /// <summary>A layer of the sprite atlas; without an atlas, or with layer -1, a flat rectangle.</summary>
    public void Sprite(int layer, float x, float y, float w, float h, uint tint = White)
    {
        (float r, float g, float b, float a) = Channels(tint);
        _hud.DrawSprite(layer, PixelX(x), PixelY(y), w * Scale, h * Scale, r, g, b, a);
    }

    /// <summary>Like <see cref="Sprite"/>, but only the middle stretches. The border is the outer quarter of the sprite, drawn <paramref name="border"/> units wide.</summary>
    public void NineSlice(int layer, float x, float y, float w, float h, float border, uint tint = White)
    {
        (float r, float g, float b, float a) = Channels(tint);
        _hud.DrawNineSlice(layer, PixelX(x), PixelY(y), w * Scale, h * Scale, border * Scale, r, g, b, a);
    }

    /// <summary>
    /// Text with its top-left corner at (x, y); the baseline is about 7/8 of <paramref name="size"/> below it. '\n' starts a new line. Size 0 and
    /// a null colour are those of the theme.
    /// </summary>
    public void Text(ReadOnlySpan<char> text, float x, float y, float size = 0, uint? color = null, bool bold = false) =>
        _hud.DrawText(text, PixelX(x), PixelY(y), SizeOf(size) * Scale, color ?? Theme.Text, bold);

    /// <summary>One line of text around <paramref name="centerX"/>.</summary>
    public void TextCentered(ReadOnlySpan<char> text, float centerX, float y, float size = 0, uint? color = null, bool bold = false) =>
        Text(text, centerX - (MeasureText(text, size, bold) * 0.5f), y, size, color, bold);

    /// <summary>Text in lines of at most <paramref name="w"/>, broken at spaces, or inside words that are wider. Returns the height.</summary>
    public float TextWrapped(ReadOnlySpan<char> text, float x, float y, float w, float size = 0, uint? color = null)
    {
        size = SizeOf(size);
        float top = y;
        while (!text.IsEmpty)
        {
            int end = text.IndexOf('\n');
            ReadOnlySpan<char> rest = (end < 0 ? text : text[..end]).TrimEnd('\r');
            text = end < 0 ? default : text[(end + 1)..];
            do
            {
                int length = FitLine(rest, w, size);
                Text(rest[..length], x, y, size, color);
                rest = rest[length..].TrimStart(' ');
                y += size * LineSpacing;
            }
            while (!rest.IsEmpty);
        }

        return y - top;
    }

    /// <summary>Width of the widest line.</summary>
    public float MeasureText(ReadOnlySpan<char> text, float size = 0, bool bold = false) =>
        _hud.MeasureText(text, SizeOf(size) * Scale, bold) / Scale;

    /// <summary>Text next to the pointer, drawn by <see cref="EndFrame"/> above everything else. The last call of a frame wins.</summary>
    public void Tooltip(string text) => _tooltip = text;

    /// <summary>
    /// Until <see cref="Unclip"/>, widgets are drawn and get the pointer only inside this rectangle. One level: a second call replaces the first.
    /// Within <see cref="BeginScroll"/> only the part inside the scroll area counts.
    /// </summary>
    public void Clip(float x, float y, float w, float h)
    {
        Area area = Area.Of(x, y, w, h);
        SetClip(true, _scrollOpen >= 0 ? area.Cut(_scrollArea) : area);
    }

    /// <summary>Ends <see cref="Clip"/>.</summary>
    public void Unclip() => SetClip(_scrollOpen >= 0, _scrollArea);

    private static (float R, float G, float B, float A) Channels(uint argb) =>
        (((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f, (argb & 255) / 255f, (argb >> 24) / 255f);

    private void SetClip(bool clipping, in Area area)
    {
        _clipping = clipping;
        _clip = area;
        if (clipping)
        {
            _hud.SetClip(PixelX(area.Left), PixelY(area.Top), (area.Right - area.Left) * Scale, (area.Bottom - area.Top) * Scale);
        }
        else
        {
            _hud.ClearClip();
        }
    }

    /// <summary>
    /// An area of the UI in window pixels, for what does not use the units of the UI, such as an area that the touch controls keep free.
    /// </summary>
    public (float Left, float Top, float Width, float Height) ToPixels(float x, float y, float w, float h) =>
        (PixelX(x), PixelY(y), w * Scale, h * Scale);

    private float PixelX(float x) => _frameArea.Left + (x * Scale);

    private float PixelY(float y) => _frameArea.Top + (y * Scale);

    private float SizeOf(float size) => size > 0 ? size : Theme.TextSize;

    private void PixelRect(float x, float y, float w, float h, uint color)
    {
        (float r, float g, float b, float a) = Channels(color);
        _hud.DrawRect(x, y, w, h, r, g, b, a);
    }

    /// <summary>A nine-slice in its own colours, or a flat rectangle if there is no sprite.</summary>
    private void Box(int sprite, float x, float y, float w, float h, uint color, uint tint = White)
    {
        if (sprite < 0)
        {
            Rect(x, y, w, h, color);
        }
        else
        {
            NineSlice(sprite, x, y, w, h, 4, tint);
        }
    }

    /// <summary>Number of characters that make the first line.</summary>
    private int FitLine(ReadOnlySpan<char> text, float width, float size)
    {
        int fits = 0;
        while (fits < text.Length)
        {
            int start = fits;
            while (start < text.Length && text[start] == ' ')
            {
                start++;
            }

            int space = text[start..].IndexOf(' ');
            int end = space < 0 ? text.Length : start + space;
            if (MeasureText(text[..end], size) > width)
            {
                break;
            }

            fits = end;
        }

        if (fits > 0 || text.IsEmpty)
        {
            return fits;
        }

        // The first word is too wide. A line has at least one character.
        do
        {
            Rune.DecodeFromUtf16(text[fits..], out _, out int length);
            if (fits > 0 && MeasureText(text[..(fits + length)], size) > width)
            {
                break;
            }

            fits += length;
        }
        while (fits < text.Length);
        return fits;
    }
}
