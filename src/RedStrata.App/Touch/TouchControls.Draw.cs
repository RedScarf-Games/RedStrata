using System;
using RedStrata.Platform;
using RedStrata.Render.GL;

namespace RedStrata.App.Touch;

public sealed partial class TouchControls
{
    /// <summary>Height in pixels of the strips that round shapes are made of.</summary>
    private const float Strip = 2;
    private const float KnobRadius = 26;
    private const float LabelSize = 17;
    private const float LineWidth = 2;

    /// <summary>
    /// Draws the controls; call it between <see cref="HudRenderer.Begin"/> and <see cref="HudRenderer.End"/>, usually last. Does nothing
    /// without a touch window. A dark edge next to a light one keeps them visible over bright and dark ground.
    /// </summary>
    public void Draw(HudRenderer hud)
    {
        ArgumentNullException.ThrowIfNull(hud);
        if (_window is not { } window || !_enabled || _opacity <= 0 || window.Width <= 0 || window.Height <= 0)
        {
            return;
        }

        float density = Density(window);
        bool menu = _map.InMenu;
        if (!menu && HasStick)
        {
            DrawStick(hud, window, density);
        }

        for (int i = 0; i < _buttonCount; i++)
        {
            TouchButton button = _buttons[i];
            if (!menu || button.InMenu)
            {
                DrawButton(hud, window, density, button, IsActive(i));
            }
        }
    }

    private bool IsActive(int button)
    {
        if (_toggled[button])
        {
            return true;
        }

        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && _fingers[i].Role == Role.Button && _fingers[i].Button == button && !_buttons[button].Toggle)
            {
                return true;
            }
        }

        return false;
    }

    private void DrawButton(HudRenderer hud, ITouchWindow window, float density, TouchButton button, bool active)
    {
        (float left, float top, float w, float h) = Place(window, density, button);
        DrawPlate(hud, density, left, top, w, h, active ? 1f : 0f, active ? 0.55f : 0.35f);
        if (button.Sprite >= 0)
        {
            float side = Math.Min(w, h) * 0.55f;
            hud.DrawSprite(button.Sprite, left + ((w - side) * 0.5f), top + ((h - side) * 0.5f), side, side, 1, 1, 1, _opacity);
            return;
        }

        float size = LabelSize * density * _size;
        float width = hud.MeasureText(button.Label, size, true);
        while (width > w * 0.8f && size > 8)
        {
            size -= 2;
            width = hud.MeasureText(button.Label, size, true);
        }

        float x = left + ((w - width) * 0.5f), y = top + ((h - size) * 0.5f);
        uint alpha = (uint)(_opacity * 255) << 24;
        uint text = active ? 0x000000u : 0xFFFFFFu, shadow = active ? 0xFFFFFFu : 0x000000u;
        float offset = Math.Max(1, MathF.Round(density));
        hud.DrawText(button.Label, x + offset, y + offset, size, alpha | shadow, true);
        hud.DrawText(button.Label, x, y, size, alpha | text, true);
    }

    private void DrawStick(HudRenderer hud, ITouchWindow window, float density)
    {
        float radius = StickRadius * density * _size;
        SafeInsets safe = window.SafeArea;
        float inset = (StickRestMargin * density * _size) + radius;
        float x = _leftHanded ? window.Width - safe.Right - inset : safe.Left + inset;
        float y = window.Height - safe.Bottom - inset;
        float knobX = x, knobY = y;
        bool held = false;
        for (int i = 0; i < MaxFingers; i++)
        {
            ref readonly Finger finger = ref _fingers[i];
            if (finger.Used && finger.Role == Role.Stick)
            {
                float dx = finger.X - finger.StartX, dy = finger.Y - finger.StartY;
                float length = MathF.Sqrt((dx * dx) + (dy * dy));
                float scale = length > radius ? radius / length : 1;
                x = finger.StartX;
                y = finger.StartY;
                knobX = x + (dx * scale);
                knobY = y + (dy * scale);
                held = true;
            }
        }

        DrawPlate(hud, density, x - radius, y - radius, radius * 2, radius * 2, 0, held ? 0.25f : 0.18f);
        float knob = KnobRadius * density * _size;
        DrawPlate(hud, density, knobX - knob, knobY - knob, knob * 2, knob * 2, 1, held ? 0.75f : 0.45f);
    }

    /// <summary>A round (or, when not square, rounded) plate: fill, a light rim and a dark edge around it.</summary>
    private void DrawPlate(HudRenderer hud, float density, float x, float y, float w, float h, float shade, float fill)
    {
        float line = Math.Max(2, MathF.Round(LineWidth * density));
        DrawRounded(hud, x, y, w, h, line, 0, 0.6f * _opacity);
        DrawRounded(hud, x + line, y + line, w - (2 * line), h - (2 * line), line, 1, 0.9f * _opacity);
        float border = 2 * line;
        DrawRounded(hud, x + border, y + border, w - (2 * border), h - (2 * border), 0, shade, fill * _opacity);
    }

    /// <summary>
    /// A grey rectangle with corners of half the shorter side, built from strips that do not overlap. With a <paramref name="line"/> width
    /// above 0 only its outline is drawn.
    /// </summary>
    private static void DrawRounded(HudRenderer hud, float x, float y, float w, float h, float line, float shade, float alpha)
    {
        if (w <= 0 || h <= 0)
        {
            return;
        }

        float radius = Math.Min(w, h) * 0.5f;
        for (float top = 0; top < h; top += Strip)
        {
            float height = Math.Min(Strip, h - top);
            float middle = top + (height * 0.5f);
            float outer = Inset(middle, h, radius);
            float innerHeight = h - (2 * line);
            if (line <= 0 || middle < line || middle > h - line || w <= 2 * line)
            {
                hud.DrawRect(x + outer, y + top, w - (2 * outer), height, shade, shade, shade, alpha);
                continue;
            }

            float inner = line + Inset(middle - line, innerHeight, Math.Max(radius - line, 0));
            float side = inner - outer;
            hud.DrawRect(x + outer, y + top, side, height, shade, shade, shade, alpha);
            hud.DrawRect(x + w - inner, y + top, side, height, shade, shade, shade, alpha);
        }
    }

    /// <summary>How far a row of a rounded rectangle starts from its left side.</summary>
    private static float Inset(float y, float height, float radius)
    {
        float fromEdge = Math.Min(y, height - y);
        if (fromEdge >= radius)
        {
            return 0;
        }

        float d = radius - fromEdge;
        return radius - MathF.Sqrt(Math.Max((radius * radius) - (d * d), 0));
    }
}
