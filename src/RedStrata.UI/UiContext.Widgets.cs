using System;
using System.Globalization;

namespace RedStrata.UI;

public sealed partial class UiContext
{
    /// <summary>
    /// The base of every widget: true once per click inside the rectangle; a finger clicks when it is lifted. A click counts for the first widget that asks for it in a frame, so
    /// of two that overlap, ask for the upper one first. <paramref name="id"/> is for gamepad focus, which does not exist yet.
    /// </summary>
    public bool Interact(UiId id, float x, float y, float w, float h, out bool hovered)
    {
        hovered = IsHovered(x, y, w, h);
        _touchLeft &= !hovered; // A slider behind this widget does not get the finger.
        if (!hovered || !_clickLeft)
        {
            return false;
        }

        _clickLeft = false;
        return true;
    }

    /// <summary>
    /// The pointer is over the rectangle and this screen gets input. Leaves the click to others; for the wheel over a list, or a tooltip.
    /// </summary>
    public bool IsHovered(float x, float y, float w, float h) =>
        InputEnabled && Area.Of(x, y, w, h).Contains(Pointer) && (!_clipping || _clip.Contains(Pointer));

    /// <summary>True once per right click inside the rectangle, for the first caller. A finger that rests is a right click; if it is used here, lifting the finger does nothing.</summary>
    public bool RightClicked(float x, float y, float w, float h)
    {
        if (!_rightClickLeft || !IsHovered(x, y, w, h))
        {
            return false;
        }

        _rightClickLeft = false;
        if (Touch)
        {
            _finger = Finger.Held;
        }

        return true;
    }

    /// <summary>
    /// True when clicked. <paramref name="size"/> is that of the label, 0 the theme's; a label that is too wide gets smaller. A disabled button looks dim and still keeps clicks from what is behind it.
    /// </summary>
    public bool Button(UiId id, string label, float x, float y, float w, float h, bool primary = false, bool enabled = true,
        float size = 0)
    {
        bool clicked = Interact(id, x, y, w, h, out bool hovered) && enabled;
        bool hot = hovered && enabled;
        int sprite = hot && Theme.ButtonHoverSprite >= 0 ? Theme.ButtonHoverSprite : Theme.ButtonSprite;
        bool filled = primary && enabled;
        Box(sprite, x, y, w, h, filled ? Theme.Primary : hot ? Theme.ButtonHover : Theme.Button, filled ? Theme.Primary : White);
        if (sprite < 0 && filled && hot)
        {
            Rect(x, y, w, h, 0x30ffffff);
        }

        size = FitText(label, w - 8, SizeOf(size));
        uint color = !enabled ? Theme.TextDim : primary ? Theme.PrimaryText : hot ? Theme.Accent : Theme.Text;
        TextCentered(label, x + (w * 0.5f), y + ((h - size) * 0.5f), size, color);
        return clicked;
    }

    /// <summary>
    /// A slider of height <see cref="SliderHeight"/> with its label and the position in percent above, or <paramref name="valueText"/> instead of
    /// the percentage. Keep that string and make a new one only when the value changes, or every frame allocates. True when the player changed
    /// the value.
    /// </summary>
    public bool Slider(UiId id, string label, ref double value, double min, double max, float x, float y, float w,
        string? valueText = null)
    {
        const float trackTop = 22, trackHeight = 14, knob = 6;
        double range = max - min;
        bool usable = range > 0 && double.IsFinite(range) && w > 0;
        float grip = Touch ? 0 : trackTop; // The track alone is too low for a finger.
        if (Grab(id, x, y + grip, w, Touch ? SliderHeight : trackHeight) && usable)
        {
            _dragged = id;
        }

        bool changed = false;
        if (InputEnabled && usable && _dragged == id)
        {
            double next = Math.Min(max, min + (Math.Clamp((_pointerX - x) / w, 0f, 1f) * range)); // Rounding can pass the end.
            changed = next != value;
            value = next;
            if (!_down)
            {
                _dragged = default; // A tap within one frame.
            }
        }

        double part = usable && value > min ? Math.Min((value - min) / range, 1) : 0;
        Text(label, x, y);
        Span<char> percent = stackalloc char[8];
        ((int)Math.Round(part * 100)).TryFormat(percent, out int length, provider: CultureInfo.InvariantCulture);
        percent[length++] = '%';
        ReadOnlySpan<char> shown = valueText is null ? percent[..length] : valueText;
        Text(shown, x + w - MeasureText(shown), y, color: Theme.Accent);
        float filled = w * (float)part;
        Rect(x, y + trackTop, w, trackHeight, Theme.Field);
        Rect(x, y + trackTop, filled, trackHeight, Theme.Primary);
        Rect(x + filled - (knob / 2), y + trackTop - 2, knob, trackHeight + 4, Theme.Text);
        return changed;
    }

    /// <summary>The text size, or a smaller one at which the text fits.</summary>
    private float FitText(string text, float width, float size)
    {
        const float smallest = 8;
        for (int i = 0; i < 4 && size > smallest; i++)
        {
            float needed = MeasureText(text, size);
            if (needed <= width)
            {
                break;
            }

            // The 8x8 font has few sizes, so a small step may change nothing.
            size = Math.Max(smallest, Math.Min(size * Math.Max(width, 0) / needed, size - (4 / Scale)));
        }

        return size;
    }
}
