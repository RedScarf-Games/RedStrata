using System;
using RedStrata.Platform;

namespace RedStrata.UI;

/// <summary>
/// One finger as a pointer. It clicks when it is lifted without having moved, right clicks when it rests, and scrolls or moves a slider when it
/// is dragged. Between touches there is no pointer, so nothing stays hovered.
/// </summary>
public sealed partial class UiContext
{
    /// <summary>A finger that moved farther than this, in density-independent pixels, drags and clicks nothing.</summary>
    private const float DragDistance = 8;

    /// <summary>A finger that rests this long, in seconds, is a right click.</summary>
    private const double LongPress = 0.4;

    /// <summary>Units between a text field and the soft keyboard.</summary>
    private const float KeyboardGap = 8;

    private Finger _finger;

    /// <summary>Where the finger came down, in pixels.</summary>
    private (float X, float Y) _touchStart;
    private float _touchLastY;
    private double _touchSince;

    /// <summary>The right click of this touch was given out, taken or not.</summary>
    private bool _heldLong;

    /// <summary>The finger came down in this frame, and no widget lies there yet.</summary>
    private bool _touchLeft;

    /// <summary>How far the finger moved down in this frame, in pixels.</summary>
    private float _touchMove;

    /// <summary>The real position in units, where <see cref="Pointer"/> leaves out small movements.</summary>
    private float _pointerX;

    /// <summary>The window whose keyboard follows the text fields, or null.</summary>
    private ITouchWindow? _keyboardWindow;

    /// <summary>This context has opened the keyboard.</summary>
    private bool _keyboardOpen;

    /// <summary>The window touch that is the pointer.</summary>
    private int _touchId;
    private bool _touchFollowed;

    /// <summary>The text field leaves the focus after the typed characters of this frame.</summary>
    private bool _done;

    /// <summary>Lower edge of the text field with the focus, in units.</summary>
    private float _focusBottom;

    private enum Finger : byte
    {
        None,

        /// <summary>Down, and may still become a click.</summary>
        Pressed,

        /// <summary>Its long press was used.</summary>
        Held,
        Dragging,

        /// <summary>Down, but the screens changed under it.</summary>
        Ignored,
    }

    /// <summary>The pointer is a finger. Then nothing hovers, so do not hide things behind a tooltip.</summary>
    public bool Touch { get; private set; }

    /// <summary>
    /// How much of <see cref="Height"/> the soft keyboard covers from below, in units. The whole UI moves up while it would cover the text field
    /// with the focus.
    /// </summary>
    public float KeyboardInset { get; private set; }

    private void ReadTouches(ITouchWindow window, ref UiInput input)
    {
        input.TouchCancelled = true; // Until there is a finger to follow.
        int found = -1;
        ReadOnlySpan<TouchPoint> touches = window.Touches;
        for (int i = 0; i < touches.Length && found < 0 && _touchFollowed && window.Focused; i++)
        {
            found = touches[i].Id == _touchId && touches[i].Phase != TouchPhase.Began ? i : -1;
        }

        // Fingers that came down while another one was the pointer stay without effect.
        for (int i = 0; i < touches.Length && found < 0 && window.Focused; i++)
        {
            found = touches[i].Phase == TouchPhase.Began && !touches[i].Claimed ? i : -1;
        }

        _touchFollowed = false;
        if (found < 0 || touches[found].Claimed || touches[found].Phase == TouchPhase.Cancelled)
        {
            return;
        }

        TouchPoint touch = touches[found];
        bool began = touch.Phase == TouchPhase.Began;
        input.TouchCancelled = false;
        input.X = began ? touch.StartX : touch.X;
        input.Y = began ? touch.StartY : touch.Y;
        input.Pressed = began;
        input.Down = _touchFollowed = touch.Phase != TouchPhase.Ended;
        _touchId = touch.Id;
    }

    /// <summary>Turns the finger into clicks and a drag. Returns the pointer in pixels.</summary>
    private (float X, float Y) FollowFinger(in UiInput input)
    {
        _pressed = _clickLeft = _rightClickLeft = _touchLeft = false;
        _touchMove = 0;
        if (input.TouchCancelled)
        {
            _finger = Finger.None;
            _down = false;
            return (Nowhere, Nowhere);
        }

        if (input.Pressed)
        {
            _finger = Finger.Pressed;
            _touchStart = (input.X, input.Y);
            _touchLastY = input.Y;
            _touchSince = _time;
            _heldLong = false;
            _touchLeft = true;
            _dragged = default;
        }

        _touchMove = _finger == Finger.None ? 0 : input.Y - _touchLastY;
        _touchLastY = input.Y;
        if (_finger is Finger.Pressed or Finger.Held && _dragged == default)
        {
            float x = input.X - _touchStart.X, y = input.Y - _touchStart.Y, limit = DragDistance * (_density > 0 ? _density : 1);
            if ((x * x) + (y * y) > limit * limit)
            {
                _finger = _finger == Finger.Pressed ? Finger.Dragging : Finger.Ignored;
            }
        }

        Finger now = _finger;
        if (now == Finger.Pressed && _dragged == default)
        {
            if (!input.Down)
            {
                _pressed = _clickLeft = true;
            }
            else if (!_heldLong && _time - _touchSince >= LongPress)
            {
                _rightClickLeft = _heldLong = true;
            }
        }

        if (!input.Down)
        {
            _finger = Finger.None;
        }

        return now is Finger.Pressed or Finger.Held ? _touchStart : (Nowhere, Nowhere);
    }

    /// <summary>
    /// For widgets that follow the pointer: true when it goes down inside the rectangle. A finger does not have to be lifted first, and will not
    /// click or scroll then.
    /// </summary>
    private bool Grab(UiId id, float x, float y, float w, float h)
    {
        if (!Touch)
        {
            return Interact(id, x, y, w, h, out _);
        }

        if (!_touchLeft || !IsHovered(x, y, w, h))
        {
            return false;
        }

        _touchLeft = _pressed = _clickLeft = false;
        return true;
    }

    /// <summary>Pixels by which the UI moves up, so that the keyboard does not cover the text field with the focus.</summary>
    private float KeyboardShift(float keyboard)
    {
        if (_focus == default || !(keyboard > 0))
        {
            return 0;
        }

        float bottom = PixelY(_focusBottom + KeyboardGap);
        return Math.Clamp(bottom - (_pixelHeight - keyboard), 0, keyboard);
    }

    /// <summary>The player closed the keyboard, for example with Back: the field is left.</summary>
    private void CheckKeyboard()
    {
        if (_keyboardOpen && _keyboardWindow is not { TextInputActive: true })
        {
            _keyboardOpen = false;
            _focus = default;
        }
    }

    private void ShowKeyboard()
    {
        if (_keyboardWindow is { } window && _keyboardOpen != IsTyping)
        {
            _keyboardOpen = window.TextInputActive = IsTyping;
        }
    }
}
