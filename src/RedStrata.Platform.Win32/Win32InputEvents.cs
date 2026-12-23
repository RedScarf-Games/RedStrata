using System;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>
/// Turns window messages into an ordered, bounded list of <see cref="InputEvent"/>. It holds no window handle, so tests can feed it messages.
/// Events collect in a pending list and become readable when a pump ends. When the list is full, mouse moves are merged first.
/// </summary>
internal sealed class Win32InputEvents
{
    /// <summary>Most events one pump can deliver.</summary>
    internal const int Capacity = 256;

    /// <summary>Position reported when the pointer leaves the client area.</summary>
    internal const float OutsidePosition = -1;

    private InputEvent[] _pending = new InputEvent[Capacity];
    private InputEvent[] _ready = new InputEvent[Capacity];
    private readonly bool[] _keysHeld = new bool[(int)Key.Count];
    private readonly bool[] _buttonsHeld = new bool[3];
    private int _pendingCount;
    private int _readyCount;
    private char _highSurrogate;
    private float _x = OutsidePosition;
    private float _y = OutsidePosition;
    private KeyModifiers _moveModifiers;

    /// <summary>True if another event of any kind fits. The pump stops reading messages when it is false, so nothing is lost.</summary>
    internal bool HasRoom => _pendingCount < Capacity || OldestMove() >= 0;

    /// <summary>True if events arrived that no pump has delivered yet.</summary>
    internal bool HasPending => _pendingCount > 0;

    /// <summary>Hides the previous pump's events, so a redraw callback inside the pump does not see them twice.</summary>
    internal void BeginPump() => _readyCount = 0;

    /// <summary>Makes the collected events readable.</summary>
    internal void EndPump()
    {
        (_pending, _ready) = (_ready, _pending);
        _readyCount = _pendingCount;
        _pendingCount = 0;
    }

    internal int Read(Span<InputEvent> output)
    {
        int n = Math.Min(_readyCount, output.Length);
        _ready.AsSpan(0, n).CopyTo(output);
        return n;
    }

    /// <summary>
    /// Adds the event for a keyboard, character, mouse or focus message; other messages are ignored.
    /// <paramref name="clientOrigin"/> is the client area's top-left corner on the screen; only the wheel message, which carries screen coordinates, uses it.
    /// </summary>
    internal void Translate(uint msg, nuint wParam, nint lParam, KeyModifiers modifiers, POINT clientOrigin = default)
    {
        switch (msg)
        {
            case Win32Const.WmKeyDown:
            case Win32Const.WmSysKeyDown:
                AddKey(true, wParam, lParam, modifiers);
                break;
            case Win32Const.WmKeyUp:
            case Win32Const.WmSysKeyUp:
                AddKey(false, wParam, lParam, modifiers);
                break;
            case Win32Const.WmChar:
                AddCharacter((uint)wParam, modifiers);
                break;
            case Win32Const.WmMouseMove:
                AddMove(LowSigned(lParam), HighSigned(lParam), modifiers);
                break;
            case Win32Const.WmMouseLeave:
                AddMove(OutsidePosition, OutsidePosition, modifiers);
                break;
            case Win32Const.WmLButtonDown:
            case Win32Const.WmLButtonUp:
                AddButton(MouseButton.Left, msg == Win32Const.WmLButtonDown, lParam, modifiers);
                break;
            case Win32Const.WmRButtonDown:
            case Win32Const.WmRButtonUp:
                AddButton(MouseButton.Right, msg == Win32Const.WmRButtonDown, lParam, modifiers);
                break;
            case Win32Const.WmMButtonDown:
            case Win32Const.WmMButtonUp:
                AddButton(MouseButton.Middle, msg == Win32Const.WmMButtonDown, lParam, modifiers);
                break;
            case Win32Const.WmMouseWheel:
                Add(new InputEvent(InputEventKind.Wheel, Key.None, modifiers, default,
                    LowSigned(lParam) - clientOrigin.X, HighSigned(lParam) - clientOrigin.Y, HighSigned((nint)wParam) / 120f, 0));
                break;
            case Win32Const.WmKillFocus:
                _highSurrogate = '\0';
                Array.Clear(_keysHeld);
                Array.Clear(_buttonsHeld);
                AddFocusLost();
                break;
            default:
                break;
        }
    }

    /// <summary>Adds a release at the last known position, for a button whose real release will never arrive.</summary>
    internal void ReleaseButton(MouseButton button, KeyModifiers modifiers)
    {
        _buttonsHeld[(int)button] = false;
        Add(new InputEvent(InputEventKind.MouseUp, Key.None, modifiers, button, _x, _y, 0, 0));
    }

    /// <summary>Adds a key-up that Windows did not send.</summary>
    internal void ReleaseKey(Key key, KeyModifiers modifiers)
    {
        _keysHeld[(int)key] = false;
        Add(new InputEvent(InputEventKind.KeyUp, key, modifiers, default, 0, 0, 0, 0));
    }

    /// <summary>Builds the modifier set from Win32 key states (a negative value means held).</summary>
    internal static KeyModifiers ToModifiers(short shift, short control, short alt) =>
        (shift < 0 ? KeyModifiers.Shift : 0) | (control < 0 ? KeyModifiers.Control : 0) | (alt < 0 ? KeyModifiers.Alt : 0);

    internal static int LowSigned(nint value) => unchecked((short)value);

    internal static int HighSigned(nint value) => unchecked((short)(value >> 16));

    /// <summary>
    /// Adds a key event. A repeat needs both the message's "was down" bit and a key-down seen here: a key held while the window gains
    /// focus starts with KeyDown, and a second physical key with the same meaning (Enter on the number pad) is a press of its own.
    /// </summary>
    private void AddKey(bool down, nuint wParam, nint lParam, KeyModifiers modifiers)
    {
        Key key = Win32GameWindow.MapKey((uint)wParam, lParam);
        if (key == Key.None)
        {
            return;
        }

        bool wasDown = ((lParam >> 30) & 1) != 0;
        InputEventKind kind = !down ? InputEventKind.KeyUp
            : wasDown && _keysHeld[(int)key] ? InputEventKind.KeyRepeat : InputEventKind.KeyDown;
        _keysHeld[(int)key] = down;
        Add(new InputEvent(kind, key, modifiers, default, 0, 0, 0, 0));
    }

    /// <summary>Adds a text event for a UTF-16 unit; a surrogate pair gives one event and a lone half gives none.</summary>
    private void AddCharacter(uint code, KeyModifiers modifiers)
    {
        char high = _highSurrogate;
        _highSurrogate = '\0';
        if (code > 0xFFFF)
        {
            return;
        }

        char unit = (char)code;
        if (char.IsHighSurrogate(unit))
        {
            _highSurrogate = unit;
            return;
        }

        int codePoint = unit;
        if (char.IsLowSurrogate(unit))
        {
            if (high == '\0')
            {
                return;
            }

            codePoint = char.ConvertToUtf32(high, unit);
        }
        else if (char.IsControl(unit))
        {
            return;
        }

        Add(new InputEvent(InputEventKind.Text, Key.None, modifiers, default, 0, 0, 0, codePoint));
    }

    private void AddMove(float x, float y, KeyModifiers modifiers)
    {
        // Windows repeats the last position when windows or cursors change.
        if (x == _x && y == _y && modifiers == _moveModifiers)
        {
            return;
        }

        _x = x;
        _y = y;
        _moveModifiers = modifiers;
        Add(new InputEvent(InputEventKind.MouseMove, Key.None, modifiers, default, x, y, 0, 0));
    }

    private void AddButton(MouseButton button, bool down, nint lParam, KeyModifiers modifiers)
    {
        _x = LowSigned(lParam);
        _y = HighSigned(lParam);
        if (!down && !_buttonsHeld[(int)button])
        {
            // The press went to another window, or a focus loss has already ended it.
            return;
        }

        _buttonsHeld[(int)button] = down;
        Add(new InputEvent(down ? InputEventKind.MouseDown : InputEventKind.MouseUp, Key.None, modifiers, button, _x, _y, 0, 0));
    }

    private void AddFocusLost()
    {
        if (!HasRoom)
        {
            // Consumers release held input on this event, so it must not be the one that is dropped.
            _pendingCount--;
        }

        Add(new InputEvent(InputEventKind.FocusLost, Key.None, KeyModifiers.None, default, 0, 0, 0, 0));
    }

    private void Add(in InputEvent e)
    {
        if (_pendingCount == Capacity)
        {
            if (e.Kind == InputEventKind.MouseMove && _pending[Capacity - 1].Kind == InputEventKind.MouseMove)
            {
                _pending[Capacity - 1] = e;
                return;
            }

            int victim = OldestMove();
            if (victim < 0)
            {
                return;
            }

            Array.Copy(_pending, victim + 1, _pending, victim, Capacity - victim - 1);
            _pendingCount--;
        }

        _pending[_pendingCount++] = e;
    }

    /// <summary>Index of the move to give up: the oldest one directly followed by another move, else the oldest; -1 if there is none.</summary>
    private int OldestMove()
    {
        int oldest = -1;
        for (int i = 0; i < _pendingCount; i++)
        {
            if (_pending[i].Kind != InputEventKind.MouseMove)
            {
                continue;
            }

            if (i + 1 < _pendingCount && _pending[i + 1].Kind == InputEventKind.MouseMove)
            {
                return i;
            }

            if (oldest < 0)
            {
                oldest = i;
            }
        }

        return oldest;
    }
}
