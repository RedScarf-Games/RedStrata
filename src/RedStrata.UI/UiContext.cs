using System;
using RedStrata.Platform;
using RedStrata.Render.GL;

namespace RedStrata.UI;

/// <summary>
/// Immediate-mode widgets drawn through a <see cref="HudRenderer"/>. Main thread only. Positions and sizes are UI units: (0, 0) is the top-left
/// corner of the safe area and <see cref="Scale"/> pixels make a unit. Colours are 0xAARRGGBB. Every frame: <see cref="BeginFrame(IGameWindow, double)"/>,
/// then widgets between <see cref="HudRenderer.Begin"/> and <see cref="HudRenderer.End"/>, with <see cref="EndFrame"/> after the last one.
/// </summary>
public sealed partial class UiContext
{
    /// <summary>Height of <see cref="Slider"/> in units.</summary>
    public const float SliderHeight = 40;

    /// <summary>Height of <see cref="TextField"/> in units.</summary>
    public const float TextFieldHeight = 32;

    private const int MaxTyped = 256;

    /// <summary>Pointer position while there is none.</summary>
    internal const float Nowhere = -1e6f;

    private const double RepeatDelay = 0.4;
    private const double RepeatInterval = 0.04;

    private readonly HudRenderer _hud;
    private readonly UiOptions _options;
    private readonly IClipboard? _clipboard;
    private readonly char[] _typed = new char[MaxTyped];
    private int _typedCount;
    private int _pixelWidth;
    private int _pixelHeight;
    private (float Left, float Top, float Right, float Bottom) _frameArea;
    private double _time;

    /// <summary>Pixels per density-independent pixel of a touch screen, else 0.</summary>
    private float _density;

    private bool _windowFocused = true;

    /// <summary>The left button is still down from the click that brought the focus.</summary>
    private bool _ignoreButton;
    private Key _repeatKey;
    private double _repeatIn;

    private bool _down;

    /// <summary>The pointer went down in this frame.</summary>
    private bool _pressed;

    /// <summary>No widget has taken the click yet.</summary>
    private bool _clickLeft;
    private bool _rightClickLeft;
    private bool _back;
    private float _wheel;
    private bool _left, _right, _home, _end, _delete, _paste;

    /// <summary>The slider that follows the pointer.</summary>
    private UiId _dragged;
    private string? _tooltip;

    private bool _clipping;
    private Area _clip;

    /// <summary>Creates a context. The caller owns everything passed in.</summary>
    /// <param name="hud">Draws the widgets.</param>
    /// <param name="theme">Null: the default theme.</param>
    /// <param name="options">Null: the default options.</param>
    /// <param name="clipboard">For pasting into text fields; null: no pasting.</param>
    public UiContext(HudRenderer hud, UiTheme? theme = null, UiOptions? options = null, IClipboard? clipboard = null)
    {
        ArgumentNullException.ThrowIfNull(hud);
        _hud = hud;
        Theme = theme ?? new UiTheme();
        _options = options ?? new UiOptions();
        _clipboard = clipboard;
        Pointer = (Nowhere, Nowhere);
    }

    /// <summary>Edges of a rectangle in units.</summary>
    private readonly record struct Area(float Left, float Top, float Right, float Bottom)
    {
        public static Area Of(float x, float y, float w, float h) => new(x, y, x + w, y + h);

        public bool Contains((float X, float Y) p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;

        public Area Cut(in Area other) => new(
            Math.Max(Left, other.Left), Math.Max(Top, other.Top),
            Math.Max(Math.Max(Left, other.Left), Math.Min(Right, other.Right)),
            Math.Max(Math.Max(Top, other.Top), Math.Min(Bottom, other.Bottom)));
    }

    public UiTheme Theme
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>The player's own factor on the automatic scale, kept within 0.5 to 3. Used from the next frame on.</summary>
    public float UserScale { get; set => field = float.IsFinite(value) ? Math.Clamp(value, 0.5f, 3f) : 1; } = 1;

    /// <summary>Pixels to keep free at the window edges, for notches and TV borders. Used from the next frame on. A touch window sets it in every frame.</summary>
    public (float Left, float Top, float Right, float Bottom) SafeArea { get; set; }

    /// <summary>Size of the safe area in units.</summary>
    public float Width { get; private set; }

    /// <inheritdoc cref="Width"/>
    public float Height { get; private set; }

    /// <summary>Pixels per unit.</summary>
    public float Scale { get; private set; } = 1;

    /// <summary>The pointer in units. It is far outside while the window has captured the mouse or has no focus, and on a touch screen
    /// while no finger is down or it is dragging.</summary>
    public (float X, float Y) Pointer { get; private set; }

    /// <summary>Wheel notches of this frame, positive away from the player; 0 without <see cref="InputEnabled"/>.</summary>
    public float Wheel => InputEnabled ? _wheel : 0;

    public bool Shift { get; private set; }

    /// <summary>
    /// Escape or its like was pressed and nothing has used it: neither a text field, which only loses the focus, nor <see cref="ScreenStack.Update"/>.
    /// </summary>
    public bool BackPressed => _back && InputEnabled;

    /// <summary>A text field has the focus.</summary>
    public bool IsTyping => _focus != default;

    /// <summary>False: widgets are drawn but get no input. <see cref="ScreenStack"/> sets it for every screen; a new frame starts with true.</summary>
    public bool InputEnabled { get; set; } = true;

    /// <summary>
    /// Starts a frame with the input of a window, after <see cref="IGameWindow.PumpEvents"/>. Without focus there is no input, and the click that
    /// brings the focus is ignored. While the window has captured the mouse there is no pointer. On an <see cref="ITouchWindow"/> the pointer is one
    /// finger that the game has not claimed, captured or not; the mouse does nothing.
    /// </summary>
    public void BeginFrame(IGameWindow window, double dt) => BeginFrame(window, dt, true);

    /// <summary>
    /// Like <see cref="BeginFrame(IGameWindow, double)"/>. If <paramref name="attended"/> is false, the window gives only its size and density, for
    /// runs without a player.
    /// </summary>
    public void BeginFrame(IGameWindow window, double dt, bool attended)
    {
        ArgumentNullException.ThrowIfNull(window);
        _keyboardWindow = null;
        UiInput none = UiInput.None;
        if (window is ITouchWindow touch)
        {
            SafeInsets safe = touch.SafeArea;
            SafeArea = (safe.Left, safe.Top, safe.Right, safe.Bottom);
            (none.Touch, none.TouchCancelled, none.Density) = (true, true, touch.Density);
            _keyboardWindow = attended ? touch : null;
        }

        if (!attended)
        {
            BeginFrame(none, window.Width, window.Height, dt);
            return;
        }

        ReadWindow(window, none, dt);
    }

    private void ReadWindow(IGameWindow window, scoped UiInput input, double dt)
    {
        Span<char> typed = stackalloc char[MaxTyped];
        bool refocused = window.Focused && !_windowFocused;
        _windowFocused = window.Focused;
        if (_windowFocused)
        {
            input.Wheel = (float)window.WheelDelta;
            input.Shift = window.IsKeyDown(Key.LeftShift) || window.IsKeyDown(Key.RightShift);
            input.Back = window.WasKeyPressed(Key.Escape);
            input.Typed = typed[..window.ReadTypedChars(typed)];
            input.Left = IsRepeated(window, Key.Left, dt);
            input.Right = IsRepeated(window, Key.Right, dt);
            input.Delete = IsRepeated(window, Key.Delete, dt);
            input.Home = window.WasKeyPressed(Key.Home);
            input.End = window.WasKeyPressed(Key.End);

            // AltGr reports the left Control key too, and may type a character.
            bool control = window.IsKeyDown(Key.LeftControl) || window.IsKeyDown(Key.RightControl);
            input.Paste = control && !window.IsKeyDown(Key.RightAlt) && window.WasKeyPressed(Key.V);

            if (_keyboardWindow is not null)
            {
                input.Done = window.WasKeyPressed(Key.Enter) || window.WasKeyPressed(Key.NumpadEnter) || input.Typed.Contains('\r');
            }

            bool down = window.IsMouseDown(MouseButton.Left), pressed = window.WasMousePressed(MouseButton.Left);
            _ignoreButton = refocused ? down : _ignoreButton && down && !pressed;
            if (!window.MouseCaptured && !input.Touch)
            {
                (double x, double y) = window.MousePosition;
                input.X = (float)x;
                input.Y = (float)y;
                input.Down = down && !_ignoreButton;
                input.Pressed = pressed && !refocused;
                input.RightPressed = window.WasMousePressed(MouseButton.Right) && !refocused;
            }
        }
        else
        {
            _ignoreButton = false;
            _repeatKey = Key.None;
        }

        if (_keyboardWindow is { } touch)
        {
            input.KeyboardInset = touch.KeyboardInset;
            ReadTouches(touch, ref input);
            CheckKeyboard();
        }

        BeginFrame(input, window.Width, window.Height, dt);
    }

    /// <summary>Starts a frame with input from anywhere.</summary>
    public void BeginFrame(in UiInput input, int pixelWidth, int pixelHeight, double dt)
    {
        _time += dt > 0 && double.IsFinite(dt) ? dt : 0;
        _frame++;
        Touch = input.Touch;
        _density = input.Touch && input.Density > 0 && float.IsFinite(input.Density) ? input.Density : 0;
        Measure(pixelWidth, pixelHeight);
        Shift = input.Shift;
        _wheel = input.Wheel;
        _back = input.Back;
        _done = input.Done;
        (_left, _right, _home, _end, _delete, _paste) = (input.Left, input.Right, input.Home, input.End, input.Delete, input.Paste);
        _typedCount = Math.Min(input.Typed.Length, MaxTyped);
        input.Typed[.._typedCount].CopyTo(_typed);
        InputEnabled = true;
        _clipping = false;
        _scrollOpen = -1;
        _tooltip = null;
        BeginTextFrame();

        float keyboard = Margin(input.KeyboardInset);
        KeyboardInset = Math.Clamp((keyboard - _frameArea.Bottom) / Scale, 0, Height);
        _frameArea.Top -= KeyboardShift(keyboard);

        (float X, float Y) pointer = (input.X, input.Y);
        _down = input.Down;
        if (input.Touch)
        {
            pointer = FollowFinger(input);
        }
        else
        {
            _finger = Finger.None;
            _touchLeft = false;
            _pressed = _clickLeft = input.Pressed;
            _rightClickLeft = input.RightPressed;
        }

        Pointer = ((pointer.X - _frameArea.Left) / Scale, (pointer.Y - _frameArea.Top) / Scale);
        _pointerX = (input.X - _frameArea.Left) / Scale;
        if (!_down)
        {
            _dragged = default;
        }
    }

    /// <summary>Draws the tooltip, and shows or hides the soft keyboard.</summary>
    public void EndFrame()
    {
        ResetClip();
        ShowKeyboard();
        if (_tooltip is not { } tip)
        {
            return;
        }

        _tooltip = null;
        const float pad = 4, offset = 14;
        float size = Theme.TextSize;
        int lines = 1 + tip.AsSpan().Count('\n');
        float w = MeasureText(tip) + (pad * 2), h = (size * (1 + ((lines - 1) * LineSpacing))) + (pad * 2);
        float x = Math.Max(0, Math.Min(Pointer.X + offset, Width - w)), y = Math.Max(0, Math.Min(Pointer.Y + offset, Height - h));
        Rect(x, y, w, h, Theme.Field);
        Text(tip, x + pad, y + pad);
    }

    /// <summary>Whether Back was pressed; uses it up.</summary>
    internal bool TakeBack()
    {
        bool back = _back;
        _back = false;
        return back;
    }

    /// <summary>Uses up the clicks, keys and typed characters of this frame.</summary>
    internal void DropInput()
    {
        _back = _pressed = _clickLeft = _rightClickLeft = _touchLeft = _done = false;
        _left = _right = _home = _end = _delete = _paste = false;
        _typedCount = 0;
        _wheel = 0;
    }

    /// <summary>No text field has the focus and no slider is dragged any more. A finger that is still down does nothing until it is lifted.</summary>
    internal void ReleaseFocus()
    {
        _finger = _finger == Finger.None ? Finger.None : Finger.Ignored;
        _focus = default;
        _dragged = default;
    }

    private static float Margin(float pixels) => pixels > 0 && float.IsFinite(pixels) ? pixels : 0;

    private void Measure(int pixelWidth, int pixelHeight)
    {
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        _frameArea = (Margin(SafeArea.Left), Margin(SafeArea.Top), Margin(SafeArea.Right), Margin(SafeArea.Bottom));
        float w = Math.Max(0, pixelWidth - _frameArea.Left - _frameArea.Right);
        float h = Math.Max(0, pixelHeight - _frameArea.Top - _frameArea.Bottom);
        float scale = Math.Min(
            _options.DesignWidth > 0 ? w / _options.DesignWidth : float.PositiveInfinity,
            _options.DesignHeight > 0 ? h / _options.DesignHeight : float.PositiveInfinity);
        if (float.IsInfinity(scale))
        {
            scale = 1;
        }

        if (_options.ScaleStep > 0)
        {
            scale = MathF.Round(scale / _options.ScaleStep) * _options.ScaleStep;
        }

        // A minimised window has no size.
        Scale = Math.Max(Math.Max(Math.Max(scale, _options.MinScale), _density * _options.TouchUnit) * UserScale, 0.01f);
        Width = w / Scale;
        Height = h / Scale;
    }

    /// <summary>The key was pressed, or is held long enough to repeat.</summary>
    private bool IsRepeated(IGameWindow window, Key key, double dt)
    {
        if (window.WasKeyPressed(key))
        {
            _repeatKey = key;
            _repeatIn = RepeatDelay;
            return true;
        }

        if (_repeatKey != key)
        {
            return false;
        }

        if (!window.IsKeyDown(key))
        {
            _repeatKey = Key.None;
            return false;
        }

        _repeatIn -= dt;
        if (_repeatIn > 0)
        {
            return false;
        }

        _repeatIn = RepeatInterval;
        return true;
    }
}
