using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.Render.GL.Tests;

namespace RedStrata.UI.Tests;

/// <summary>A context without a window or OpenGL. One <see cref="Frame"/> is one frame of a game; input lasts for one frame, only the pointer stays.</summary>
internal sealed class UiRig
{
    private readonly HudRenderer _hud = new(FakeGl.Create());
    private readonly int _width;
    private readonly int _height;

    public UiRig(int width = 1280, int height = 720, UiOptions? options = null, IClipboard? clipboard = null, UiTheme? theme = null)
    {
        _width = width;
        _height = height;
        Ui = new UiContext(_hud, theme, options, clipboard);
    }

    public UiContext Ui { get; }

    public HudRenderer Hud => _hud;

    public ScreenStack Screens { get; } = new();

    /// <summary>Pointer in pixels.</summary>
    public (float X, float Y) At { get; set; } = (-1, -1);

    public List<FakeGl.Quad> Quads { get; private set; } = new();

    /// <summary>A click at a place, in pixels.</summary>
    public void Click(float x, float y, Action draw)
    {
        At = (x, y);
        Frame(draw, new UiInput { Pressed = true, Down = true });
    }

    public void Frame(Action draw) => Frame(draw, default);

    public void Frame(Action draw, UiInput input, double dt = 0.01)
    {
        (input.X, input.Y) = At;
        Ui.BeginFrame(input, _width, _height, dt);
        Quads = FakeGl.Frame(_hud, _width, _height, () =>
        {
            draw();
            Ui.EndFrame();
        });
    }

    /// <summary>A frame of a game with screens.</summary>
    public void ScreenFrame(UiInput input = default)
    {
        (input.X, input.Y) = At;
        Ui.BeginFrame(input, _width, _height, 0.01);
        Screens.Update(Ui, 0.01);
        Quads = FakeGl.Frame(_hud, _width, _height, () =>
        {
            Screens.Draw(Ui);
            Ui.EndFrame();
        });
    }

    public void ScreenClick(float x, float y)
    {
        At = (x, y);
        ScreenFrame(new UiInput { Pressed = true, Down = true });
    }

    /// <summary>What the 8x8 glyphs of the last frame say, without spaces; '~' stands between lines.</summary>
    public string Written()
    {
        var text = new StringBuilder();
        float line = float.NaN;
        foreach (FakeGl.Quad q in Quads)
        {
            if (q.IsFlat || q.Layer != -1)
            {
                continue;
            }

            if (q.Y != line && text.Length > 0)
            {
                text.Append('~');
            }

            line = q.Y;
            text.Append(CharOf(q));
        }

        return text.ToString();
    }

    private static char CharOf(FakeGl.Quad q)
    {
        float u = (q.U0 + q.U1) / 2, v = (q.V0 + q.V1) / 2; // A clipped glyph has a part of its cell.
        for (char c = ' '; c < 0x2200; c++)
        {
            HudVertices.GlyphUv(c, out float u0, out float v0, out float u1, out float v1);
            if (u > u0 && u < u1 && v > v0 && v < v1 && (c == '?' || !Font8x8.Glyph(c).SequenceEqual(Font8x8.Glyph('?'))))
            {
                return c;
            }
        }

        throw new InvalidOperationException("Not a glyph.");
    }
}

internal sealed class FakeClipboard : IClipboard
{
    public string? Text { get; set; }

    public string? GetText(int maxChars) => Text is { } text && text.Length <= maxChars ? text : null;

    public bool SetText(string text)
    {
        Text = text;
        return true;
    }
}
