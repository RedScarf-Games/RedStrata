using System;

namespace RedStrata.Platform.Mobile;

/// <summary>
/// Input on its way from the UI thread to the game thread. Bounded; the caller holds the session lock. The end of a finger and the release of a
/// key are never lost: each finger that is down keeps one queue entry free, and keys are stored as state.
/// </summary>
internal sealed class InputInbox
{
    public const int TouchCapacity = 256;
    public const int TextCapacity = 256;
    public const int CharsPerFrame = 32;

    /// <summary>Waiting events. Their id is the finger slot, not the number of the system.</summary>
    private readonly TouchEvent[] _events = new TouchEvent[TouchCapacity];
    private readonly int[] _fingerIds = new int[TouchFrame.Capacity];
    private readonly TouchEvent[] _lastSeen = new TouchEvent[TouchFrame.Capacity];
    private readonly TouchPoint[] _delivered = new TouchPoint[TouchFrame.Capacity];
    private readonly char[] _text = new char[TextCapacity];
    private int _eventCount;
    private int _fingersDown;
    private int _downSlots;
    private int _deliveredSlots; // Fingers the game has seen begin and not end.
    private int _textCount;
    private UInt128 _keysDown;
    private UInt128 _keysPressed;

    public void Touch(in TouchEvent e)
    {
        int slot = SlotOf(e.Id);
        bool finite = float.IsFinite(e.X) && float.IsFinite(e.Y);
        switch (e.Phase)
        {
            case TouchPhase.Began when finite:
                if (slot >= 0)
                {
                    End(slot, TouchPhase.Cancelled); // The system lost the end of the earlier touch.
                }

                Begin(e);
                break;
            case TouchPhase.Held when finite && slot >= 0:
                Move(slot, e.X, e.Y);
                break;
            case TouchPhase.Ended or TouchPhase.Cancelled when slot >= 0:
                if (finite)
                {
                    _lastSeen[slot] = new TouchEvent(slot, TouchPhase.Held, e.X, e.Y);
                }

                End(slot, e.Phase);
                break;
        }
    }

    public void Key(Key key, bool down)
    {
        if (key <= Platform.Key.None || key >= Platform.Key.Count)
        {
            return;
        }

        UInt128 bit = UInt128.One << (int)key;
        if (down)
        {
            _keysPressed |= bit & ~_keysDown;
            _keysDown |= bit;
        }
        else
        {
            _keysDown &= ~bit;
        }
    }

    public void Text(ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length && _textCount < TextCapacity; i++)
        {
            char c = text[i] == '\n' ? '\r' : text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    continue;
                }

                if (_textCount + 2 > TextCapacity)
                {
                    return;
                }

                _text[_textCount++] = c;
                _text[_textCount++] = text[++i];
            }
            else if (c is '\b' or '\r' || (!char.IsControl(c) && !char.IsSurrogate(c)))
            {
                _text[_textCount++] = c;
            }
        }
    }

    public void ReleaseKeys()
    {
        _keysDown = 0;
        _keysPressed = 0;
    }

    /// <summary>
    /// For a suspension. Drops all waiting input, cancels the fingers the game has seen and releases all keys. Later events of the fingers that
    /// were down are ignored.
    /// </summary>
    public void ReleaseAll()
    {
        _eventCount = 0;
        for (int slot = 0; slot < TouchFrame.Capacity; slot++)
        {
            if ((_deliveredSlots & (1 << slot)) != 0)
            {
                _events[_eventCount++] = new TouchEvent(slot, TouchPhase.Cancelled, _delivered[slot].X, _delivered[slot].Y);
            }
        }

        _downSlots = 0;
        _fingersDown = 0;
        _textCount = 0;
        ReleaseKeys();
    }

    public void TakeTouches(TouchFrame frame, double now)
    {
        frame.Advance();
        int waiting = 0;
        int kept = 0;
        for (int i = 0; i < _eventCount; i++)
        {
            TouchEvent e = _events[i];
            int bit = 1 << e.Id;
            if ((waiting & bit) != 0 || !frame.TryApply(e, now))
            {
                waiting |= bit; // Keep the order of this finger.
                _events[kept++] = e;
            }
        }

        _eventCount = kept;
        _deliveredSlots = 0;
        foreach (TouchPoint touch in frame.Touches)
        {
            if (touch.Phase is TouchPhase.Began or TouchPhase.Held)
            {
                _deliveredSlots |= 1 << touch.Id;
                _delivered[touch.Id] = touch;
            }
        }
    }

    public void TakeKeys(out UInt128 down, out UInt128 pressed)
    {
        down = _keysDown;
        pressed = _keysPressed;
        _keysPressed = 0;
    }

    /// <summary>Moves at most <see cref="CharsPerFrame"/> characters to <paramref name="output"/> and returns their number.</summary>
    public int TakeText(Span<char> output)
    {
        int count = Math.Min(Math.Min(_textCount, CharsPerFrame), output.Length);
        if (count > 0 && count < _textCount && char.IsHighSurrogate(_text[count - 1]))
        {
            count--;
        }

        _text.AsSpan(0, count).CopyTo(output);
        _text.AsSpan(count, _textCount - count).CopyTo(_text);
        _textCount -= count;
        return count;
    }

    private bool IsDown(int slot) => (_downSlots & (1 << slot)) != 0;

    private int SlotOf(int id)
    {
        for (int slot = 0; slot < TouchFrame.Capacity; slot++)
        {
            if (IsDown(slot) && _fingerIds[slot] == id)
            {
                return slot;
            }
        }

        return -1;
    }

    private void Begin(in TouchEvent e)
    {
        // Room for this event, its end and the ends of the fingers that are down.
        if (_fingersDown == TouchFrame.Capacity || TouchCapacity - _eventCount < _fingersDown + 2)
        {
            return;
        }

        int slot = 0;
        while (IsDown(slot))
        {
            slot++;
        }

        _downSlots |= 1 << slot;
        _fingersDown++;
        _fingerIds[slot] = e.Id;
        _lastSeen[slot] = new TouchEvent(slot, TouchPhase.Began, e.X, e.Y);
        _events[_eventCount++] = _lastSeen[slot];
    }

    private void Move(int slot, float x, float y)
    {
        var move = new TouchEvent(slot, TouchPhase.Held, x, y);
        _lastSeen[slot] = move;
        for (int i = _eventCount - 1; i >= 0; i--)
        {
            if (_events[i].Id == slot)
            {
                if (_events[i].Phase == TouchPhase.Held)
                {
                    _events[i] = move;
                    return;
                }

                break;
            }
        }

        if (TouchCapacity - _eventCount > _fingersDown)
        {
            _events[_eventCount++] = move;
        }
    }

    private void End(int slot, TouchPhase phase)
    {
        _downSlots &= ~(1 << slot);
        _fingersDown--;
        _events[_eventCount++] = _lastSeen[slot] with { Phase = phase };
    }
}
