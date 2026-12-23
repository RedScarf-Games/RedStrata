using System;
using RedStrata.App.Touch;
using RedStrata.Platform;

namespace RedStrata.App;

/// <summary>
/// Input actions and mouse capture. Main thread only. For screens and text input read the raw window instead, but leave its
/// <see cref="IGameWindow.MouseCaptured"/> to <see cref="CaptureMouse"/>.
/// <para>
/// On an <see cref="ITouchWindow"/> the controls of <see cref="Touch"/> press the buttons, the mouse is captured without a click whenever no
/// menu is open, and with <see cref="GameSettings.EscapeQuits"/> one Escape quits.
/// </para>
/// </summary>
public sealed partial class InputMap
{
    private static readonly UInt128 MouseMask = ((UInt128.One << InputButton.MouseButtonCount) - 1) << InputButton.FirstMouseBit;
    private static readonly UInt128 EscapeMask = UInt128.One << (int)Key.Escape;

    /// <summary>Keys that type a character.</summary>
    private static readonly UInt128 PrintableMask = KeyRange(Key.A, Key.Space) | KeyRange(Key.Minus, Key.Equals) | KeyRange(Key.Comma, Key.Backtick)
        | KeyRange(Key.Numpad0, Key.NumpadAdd) | KeyRange(Key.IntlBackslash, Key.IntlBackslash);

    private IGameWindow? _window;
    private bool _touchScreen;
    private bool _unattended;
    private bool _focused;
    private bool _captured;
    private bool _capture = true;
    /// <summary>What the game set. <see cref="_menuOpen"/> is what counts: this, or the game is loading.</summary>
    private bool _gameMenuOpen;
    private bool _loading;
    private bool _menuOpen;
    private bool _textInput;

    /// <summary>The first frame captures without a click.</summary>
    private bool _starting;
    private bool _inStep;

    private UInt128 _down;

    /// <summary>Went down in this frame.</summary>
    private UInt128 _pressed;

    /// <summary>Went down since the last step.</summary>
    private UInt128 _latched;

    /// <summary>Like <see cref="_pressed"/> and <see cref="_latched"/>, for actions of <see cref="BindAlways"/>: menus and the mouse do not matter.</summary>
    private UInt128 _alwaysPressed;
    private UInt128 _alwaysLatched;

    /// <summary>
    /// Mouse buttons of a click that only brought the focus or the mouse back, the Escape key after it freed the mouse, and what closed a menu.
    /// They read as up until released.
    /// </summary>
    private UInt128 _swallowed;
    private double _lookX;
    private double _lookY;
    private double _wheel;

    internal InputMap()
    {
        Touch = new TouchControls(this);
    }

    /// <summary>The on-screen controls. Set them up at any time; the game draws them with <see cref="TouchControls.Draw"/>.</summary>
    public TouchControls Touch { get; }

    /// <summary>
    /// The game wants the mouse for looking around: hidden, confined and with relative motion. Set it to false in games played with
    /// a free cursor; actions keep working then, and <see cref="Pointer"/> and the members beside it work. For menus use <see cref="MenuOpen"/>.
    /// The mouse is captured at the start and when this changes from false to true, if the window has focus. After a focus loss, or after
    /// Escape with <see cref="GameSettings.EscapeQuits"/>, the player clicks to capture it again.
    /// </summary>
    public bool CaptureMouse
    {
        get => _capture;
        set
        {
            if (value == _capture)
            {
                return;
            }

            _capture = value;
            Touch.ReleaseWorld();
            ResetPointer();
            if (!value)
            {
                Free();
            }
            else if (_focused && !_unattended && !_menuOpen)
            {
                Capture();
            }
        }
    }

    /// <summary>
    /// A menu is open: the mouse is free and actions of <see cref="Bind"/> read as released. When it closes, the game gets the mouse back if
    /// <see cref="CaptureMouse"/> is set and the window has focus; the key or click that closed it does not reach those actions. While it is
    /// open, <see cref="GameSettings.EscapeQuits"/> has no effect: Escape belongs to the menu. Set it after the last change of the open screens in
    /// a frame. A game that starts in a menu sets it in <see cref="GameApp.OnLoad"/>, or the first frame captures the mouse.
    /// </summary>
    public bool MenuOpen
    {
        get => _gameMenuOpen;
        set
        {
            _gameMenuOpen = value;
            SetMenu(value || _loading);
        }
    }

    /// <summary>Like an open menu, except that Escape always quits.</summary>
    internal bool Loading
    {
        get => _loading;
        set
        {
            _loading = value;
            SetMenu(value || _gameMenuOpen);
        }
    }

    /// <summary>For the touch controls: <see cref="MenuOpen"/> or <see cref="Loading"/>.</summary>
    internal bool InMenu => _menuOpen;

    /// <summary>The player types text: keys that type a character trigger no action, also none of <see cref="BindAlways"/>.</summary>
    public bool TextInput
    {
        get => _textInput;
        set
        {
            if (value && !_textInput)
            {
                _latched &= ~PrintableMask;
                _alwaysLatched &= ~PrintableMask;
            }

            _textInput = value;
        }
    }

    /// <summary>The game has the mouse now.</summary>
    public bool MouseCaptured => _captured;

    /// <summary>
    /// Mouse motion of this frame, positive to the right, 0 while not captured. Read it in <see cref="GameApp.OnFrame"/>: several steps of
    /// one frame would see the same motion again.
    /// </summary>
    public double LookX => _captured ? _lookX : 0;

    /// <summary>Like <see cref="LookX"/>, positive down.</summary>
    public double LookY => _captured ? _lookY : 0;

    /// <summary>
    /// Wheel notches of this frame, positive away from the player, 0 while <see cref="MenuOpen"/>. Read it in <see cref="GameApp.OnFrame"/>,
    /// like <see cref="LookX"/>.
    /// </summary>
    public double Wheel => _menuOpen ? 0 : _wheel;

    private bool Active => _focused && !_unattended && !_menuOpen && (_captured || !_capture);

    /// <summary>Buttons that trigger nothing now.</summary>
    private UInt128 Muted => _textInput ? PrintableMask : 0;

    /// <summary>Makes an action that any of the buttons triggers. Without buttons it never triggers.</summary>
    public InputAction Bind(params InputButton[] buttons) => new(this, MaskOf(buttons), always: false);

    /// <summary>
    /// Like <see cref="Bind"/>, but the action works whenever the window has focus: also in menus and without the mouse. For opening and
    /// closing menus, Escape and function keys.
    /// </summary>
    public InputAction BindAlways(params InputButton[] buttons) => new(this, MaskOf(buttons), always: true);

    /// <summary>Replaces the buttons of an action.</summary>
    public void Rebind(InputAction action, params InputButton[] buttons)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.Map != this)
        {
            throw new ArgumentException("The action belongs to another input map.", nameof(action));
        }

        action.Buttons = MaskOf(buttons);
    }

    /// <summary>-1, 0 or 1 from two held actions; 0 when both are held.</summary>
    public static double Axis(InputAction positive, InputAction negative)
    {
        ArgumentNullException.ThrowIfNull(positive);
        ArgumentNullException.ThrowIfNull(negative);
        return (positive.Held ? 1 : 0) - (negative.Held ? 1 : 0);
    }

    /// <summary>
    /// Like <see cref="Axis"/>, but while a finger is on the touch stick and the actions are two opposite directions of it, its analog value
    /// from -1 to 1.
    /// </summary>
    public double AxisValue(InputAction positive, InputAction negative)
    {
        ArgumentNullException.ThrowIfNull(positive);
        ArgumentNullException.ThrowIfNull(negative);
        bool usable = (positive.Always || Active) && (negative.Always || Active);
        return usable && Touch.TryGetAxis(positive.Buttons & ~Muted, negative.Buttons & ~Muted, out double analog)
            ? analog
            : Axis(positive, negative);
    }

    internal bool IsHeld(UInt128 buttons, bool always)
    {
        UInt128 tapped = !_inStep ? 0 : always ? _alwaysLatched : _latched;
        return (always || Active) && ((_down | tapped) & buttons & ~Muted) != 0;
    }

    internal bool IsPressed(UInt128 buttons, bool always)
    {
        UInt128 pressed = always ? (_inStep ? _alwaysLatched : _alwaysPressed) : (_inStep ? _latched : _pressed);
        return (always || Active) && (pressed & buttons & ~Muted) != 0;
    }

    /// <summary>Starts reading the window. Until then, and after <see cref="Detach"/>, every action reads as released.</summary>
    internal void Attach(IGameWindow window, bool unattended)
    {
        _window = window;
        _unattended = unattended;
        _focused = window.Focused;
        _starting = true;
        _touchScreen = window is ITouchWindow;
        Touch.Attach(window as ITouchWindow);
    }

    /// <summary>Gives the mouse back to the player for good.</summary>
    internal void Detach()
    {
        _focused = false;
        ReleaseAll();
        Free();
        Touch.Attach(null);
        _window = null;
    }

    /// <summary>Reads the window after <see cref="IGameWindow.PumpEvents"/>. Returns true if the player pressed Escape to quit.</summary>
    internal bool BeginFrame(bool escapeQuits)
    {
        if (_window is not { } window || _unattended)
        {
            return false;
        }

        bool refocused = window.Focused && !_focused;
        bool starting = _starting;
        _starting = false;
        _focused = window.Focused;
        _lookX = 0;
        _lookY = 0;
        _wheel = 0;
        if (!_focused)
        {
            ReleaseAll();
            Free();
            return false;
        }

        ReadButtons(window);
        if (_touchScreen)
        {
            // No click is needed. Before the virtual buttons are added, because capturing swallows the mouse buttons that are down.
            if (_capture && !_menuOpen)
            {
                Capture();
            }

            Touch.Update();
            _down |= Touch.Down;
            _pressed |= Touch.Pressed;
        }

        _wheel = window.WheelDelta;
        _swallowed &= _down & ~_pressed; // A button that went down again was released in between.
        // With the focus, a button that is only down was pressed in the pump that also reported the loss.
        bool clicked = ((refocused ? _pressed | _down : _pressed) & MouseMask) != 0;
        if (refocused && !_touchScreen)
        {
            SwallowMouseButtons();
        }

        bool quit = false;
        if ((_loading || (escapeQuits && !_menuOpen)) && (_pressed & EscapeMask) != 0)
        {
            quit = _touchScreen || !_captured; // A phone has no pointer to give back first. While loading the mouse is free.
            Free();

            // This press is used up, also if the game opens a menu in this frame and actions work again.
            _pressed &= ~EscapeMask;
            _swallowed |= EscapeMask;
        }
        else if (_captured)
        {
            (_lookX, _lookY) = window.MouseDelta;
        }
        else if (_capture && !_menuOpen && (clicked || starting))
        {
            Capture();
        }

        if (_captured && _touchScreen)
        {
            _lookX += Touch.LookX;
            _lookY += Touch.LookY;
        }

        _down &= ~_swallowed;
        ReadPointer(window);
        if (Active)
        {
            _latched |= _pressed & ~Muted;
        }

        _alwaysPressed = _pressed;
        _alwaysLatched |= _pressed & ~Muted;

        return quit;
    }

    internal void BeginStep() => _inStep = true;

    internal void EndStep()
    {
        _inStep = false;
        _latched = 0;
        _alwaysLatched = 0;
    }

    private static UInt128 KeyRange(Key first, Key last) => ((UInt128.One << (last - first + 1)) - 1) << (int)first;

    private static UInt128 MaskOf(InputButton[] buttons)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        UInt128 mask = 0;
        foreach (InputButton button in buttons)
        {
            mask |= button.Mask;
        }

        return mask;
    }

    /// <summary>
    /// Lets go of every key, button and finger, for a suspension. What is still held counts again when it is pressed anew.
    /// </summary>
    internal void ReleaseAll()
    {
        Touch.ReleaseAll();
        ResetPointer();
        _lookX = 0;
        _lookY = 0;
        _down = 0;
        _pressed = 0;
        _latched = 0;
        _alwaysPressed = 0;
        _alwaysLatched = 0;
        _swallowed = 0;
        _wheel = 0;
    }

    private void SetMenu(bool open)
    {
        if (open == _menuOpen)
        {
            return;
        }

        _menuOpen = open;
        ResetPointer();
        if (open)
        {
            _down &= ~Touch.ReleaseForMenu();
            Free();
        }
        else
        {
            // What went down in this frame was for the menu, also if it is held on. Keys held for longer count again.
            _swallowed |= _pressed & _down;
            _down &= ~_swallowed;
            SwallowMouseButtons();
            _wheel = 0;
            if (_capture && _focused && !_unattended)
            {
                Capture();
            }
        }

        _pressed = 0;
        _latched = 0;
    }

    private void ReadButtons(IGameWindow window)
    {
        _down = 0;
        _pressed = 0;
        for (int i = (int)Key.None + 1; i < (int)Key.Count; i++)
        {
            UInt128 bit = UInt128.One << i;
            _down |= window.IsKeyDown((Key)i) ? bit : 0;
            _pressed |= window.WasKeyPressed((Key)i) ? bit : 0;
        }

        for (int i = 0; i < InputButton.MouseButtonCount; i++)
        {
            UInt128 bit = UInt128.One << (InputButton.FirstMouseBit + i);
            _down |= window.IsMouseDown((MouseButton)i) ? bit : 0;
            _pressed |= window.WasMousePressed((MouseButton)i) ? bit : 0;
        }
    }

    private void Capture()
    {
        if (_window is null || _captured)
        {
            return;
        }

        _window.MouseCaptured = true;
        _captured = true;
        _lookX = 0;
        _lookY = 0;
        SwallowMouseButtons();
    }

    private void Free()
    {
        if (_captured)
        {
            _captured = false;
            _latched = 0;
            _window!.MouseCaptured = false;
        }
    }

    private void SwallowMouseButtons()
    {
        _swallowed |= _down & MouseMask;
        _down &= ~MouseMask;
        _pressed &= ~MouseMask;
        _latched &= ~MouseMask;
        _alwaysPressed &= ~MouseMask;
        _alwaysLatched &= ~MouseMask;
    }
}
