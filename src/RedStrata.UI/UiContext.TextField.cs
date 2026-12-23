using System;
using System.Buffers;

namespace RedStrata.UI;

public sealed partial class UiContext
{
    /// <summary>The field cuts pasted text to its own limit, but clipboard text that is longer than this is not read at all.</summary>
    private const int MaxPaste = 1 << 20;
    private const float FieldPadding = 6;

    /// <summary>The text field with the focus. Only one, so its editing state is kept once.</summary>
    private UiId _focus;

    /// <summary>The field was there and could get input in this frame.</summary>
    private bool _focusSeen;
    private int _caret;

    /// <summary>Units of text hidden to the left of the field.</summary>
    private float _scroll;

    /// <summary>First half of a character whose second half comes with the next typed one.</summary>
    private char _highSurrogate;
    private double _caretSince;

    /// <summary>
    /// A line of editable text of height <see cref="TextFieldHeight"/>. A click gives it the focus; a click elsewhere, Back, <see cref="UiInput.Done"/>, or a
    /// frame without the field takes it away. On a touch screen the soft keyboard is there while a field has the focus. Takes every character except control characters, up to <paramref name="maxLength"/> UTF-16 units; one that needs
    /// two is never split. <paramref name="hint"/> shows while the text is empty and the field has no focus. True when the player changed the text.
    /// </summary>
    public bool TextField(UiId id, ref string text, int maxLength, float x, float y, float w, string hint = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);
        const float h = TextFieldHeight;
        float left = x + FieldPadding, room = Math.Max(0, w - (FieldPadding * 2));
        if (Interact(id, x, y, w, h, out _))
        {
            if (_focus != id)
            {
                _focus = id;
                _scroll = 0;
                _highSurrogate = '\0';
            }

            _caret = CaretAt(text, Pointer.X - left + _scroll);
            _caretSince = _time;
        }
        else if (_pressed && InputEnabled && _focus == id)
        {
            _focus = default;
        }

        bool active = InputEnabled && _focus == id;
        bool changed = false;
        float caretX = 0;
        if (active)
        {
            _focusSeen = true;
            _focusBottom = y + h;
            changed = Edit(ref text, maxLength);
            if (_done)
            {
                _focus = default;
                _done = false;
            }

            caretX = MeasureText(text.AsSpan(0, _caret));
            float hidden = Math.Max(0, MeasureText(text) - room);
            _scroll = Math.Clamp(_scroll, Math.Min(Math.Max(0, caretX - room), hidden), Math.Min(caretX, hidden));
        }

        Rect(x - 2, y - 2, w + 4, h + 4, active ? Theme.Accent : Theme.TextDim);
        Rect(x, y, w, h, Theme.Field);

        // The caret after the last character needs a little more than the text.
        bool clipping = _clipping;
        Area clip = _clip, inside = Area.Of(left, y, room + 2, h);
        SetClip(true, clipping ? inside.Cut(clip) : inside);
        float top = y + ((h - Theme.TextSize) * 0.5f);
        bool showHint = text.Length == 0 && !active;
        Text(showHint ? hint : text, left - (active ? _scroll : 0), top, color: showHint ? Theme.TextDim : Theme.Text);
        if (active && ((long)((_time - _caretSince) * 2) & 1) == 0)
        {
            Rect(left + caretX - _scroll, top, 2, Theme.TextSize, Theme.Text);
        }

        SetClip(clipping, clip);
        return changed;
    }

    private void BeginTextFrame()
    {
        if (!_focusSeen)
        {
            _focus = default;
        }

        _focusSeen = false;
        if (_back && _focus != default)
        {
            _focus = default;
            _back = false;
        }
    }

    /// <summary>Start of the character that ends at an index.</summary>
    private static int Before(string text, int index) =>
        index >= 2 && char.IsSurrogatePair(text[index - 2], text[index - 1]) ? index - 2 : Math.Max(0, index - 1);

    /// <summary>End of the character that starts at an index.</summary>
    private static int After(string text, int index) =>
        index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]) ? index + 2 : Math.Min(text.Length, index + 1);

    private int CaretAt(string text, float x)
    {
        float before = 0;
        for (int i = 0; i < text.Length;)
        {
            int next = After(text, i);
            float after = MeasureText(text.AsSpan(0, next));
            if (x < (before + after) * 0.5f)
            {
                return i;
            }

            before = after;
            i = next;
        }

        return text.Length;
    }

    /// <summary>Applies the keys and typed characters of this frame, once.</summary>
    private bool Edit(ref string text, int maxLength)
    {
        string old = text;

        // The game may have changed the text since the last frame.
        _caret = Math.Clamp(_caret, 0, text.Length);
        if (_caret > 0 && _caret < text.Length && char.IsSurrogatePair(text[_caret - 1], text[_caret]))
        {
            _caret--;
        }

        int caret = _caret;
        _caret = _home ? 0 : _end ? text.Length : _left ? Before(text, _caret) : _right ? After(text, _caret) : _caret;
        if (_delete)
        {
            text = text.Remove(_caret, After(text, _caret) - _caret);
        }

        if (_paste && _clipboard?.GetText(MaxPaste) is { } pasted)
        {
            _highSurrogate = '\0';
            Insert(ref text, pasted, maxLength);
            _highSurrogate = '\0';
        }

        ReadOnlySpan<char> typed = _typed.AsSpan(0, _typedCount);
        while (!typed.IsEmpty)
        {
            int backspace = typed.IndexOf('\b');
            Insert(ref text, backspace < 0 ? typed : typed[..backspace], maxLength);
            if (backspace < 0)
            {
                break;
            }

            int start = Before(text, _caret);
            text = text.Remove(start, _caret - start);
            _caret = start;
            _highSurrogate = '\0';
            typed = typed[(backspace + 1)..];
        }

        _left = _right = _home = _end = _delete = _paste = false;
        _typedCount = 0;
        bool changed = !string.Equals(old, text, StringComparison.Ordinal);
        if (changed || caret != _caret)
        {
            _caretSince = _time;
        }

        return changed;
    }

    /// <summary>Inserts the allowed characters at the caret, until the first one without room.</summary>
    private void Insert(ref string text, ReadOnlySpan<char> added, int maxLength)
    {
        int room = maxLength - text.Length;
        if (added.IsEmpty || room <= 0)
        {
            return;
        }

        char[] buffer = ArrayPool<char>.Shared.Rent(Math.Min(room, added.Length + 1));
        int count = 0;
        foreach (char c in added)
        {
            if (char.IsHighSurrogate(c))
            {
                _highSurrogate = c;
                continue;
            }

            bool pair = char.IsLowSurrogate(c) && _highSurrogate != '\0';
            if (char.IsControl(c) || (char.IsLowSurrogate(c) && !pair))
            {
                _highSurrogate = '\0';
                continue;
            }

            if (count + (pair ? 2 : 1) > room)
            {
                break;
            }

            if (pair)
            {
                buffer[count++] = _highSurrogate;
            }

            _highSurrogate = '\0';
            buffer[count++] = c;
        }

        if (count > 0)
        {
            text = string.Concat(text.AsSpan(0, _caret), buffer.AsSpan(0, count), text.AsSpan(_caret));
            _caret += count;
        }

        ArrayPool<char>.Shared.Return(buffer);
    }
}
