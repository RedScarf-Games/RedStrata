using System;
using RedStrata.Platform;

namespace RedStrata.App;

public sealed partial class InputMap
{
    /// <summary>A mouse that moved less while its button is down still clicks. In pixels at 96 dpi.</summary>
    private const double ClickSlop = 4;

    /// <summary>Four notches double or halve the size.</summary>
    private const double PinchPerNotch = 0.25;

    /// <summary>A quarter turn is about 310 pixels at 96 dpi.</summary>
    private const double RadiansPerPixel = 0.005;

    private static readonly UInt128 LeftMask = ((InputButton)MouseButton.Left).Mask;

    private UInt128 _panButtons = LeftMask | ((InputButton)MouseButton.Middle).Mask;
    private UInt128 _turnButtons = ((InputButton)MouseButton.Right).Mask;
    private PointerState _pointer;
    private double _panX;
    private double _panY;
    private double _pinch;
    private double _turn;
    private double _tilt;
    private double _mouseX;
    private double _mouseY;

    /// <summary>The one button that drags now, or 0. Others that go down meanwhile are left out.</summary>
    private UInt128 _dragButton;
    private bool _dragOnWorld;
    private bool _dragMoved;
    private double _dragX;
    private double _dragY;

    /// <summary>
    /// The mouse or the fingers of a game with a free cursor, so with <see cref="CaptureMouse"/> false. Otherwise
    /// <see cref="PointerState.Over"/> is <see cref="PointerOver.None"/>. Read it in <see cref="GameApp.OnFrame"/>, like all members below.
    /// Tell the map every frame where the UI of the game is, with <see cref="Touch.TouchControls.Reserve"/>; that counts for the mouse too.
    /// </summary>
    public PointerState Pointer => _capture ? Idle(PointerOver.None) : _menuOpen ? Idle(PointerOver.Ui) : _pointer;

    /// <summary>
    /// Pixels that the world was dragged to the right in this frame: by a button of <see cref="BindPan"/>, one finger or two. A drag that began
    /// on the UI or a touch button never counts, here and in the members below.
    /// </summary>
    public double PanX => Motion(_panX);

    /// <summary>Like <see cref="PanX"/>, positive down.</summary>
    public double PanY => Motion(_panY);

    /// <summary>
    /// How much larger the world gets in this frame, in doublings: 1 is twice as large, -1 half as large. From two fingers, or from the wheel
    /// while the pointer is over the world. The fixed point is <see cref="Pointer"/>.
    /// </summary>
    public double Pinch => Motion(_pinch);

    /// <summary>
    /// Radians the world was turned in this frame, clockwise as seen from above: by two fingers, or by a button of <see cref="BindTurn"/>
    /// dragged to the left.
    /// </summary>
    public double Turn => Motion(_turn);

    /// <summary>Radians the world was tilted in this frame, positive to see it more from above. Only the mouse does that, dragged down.</summary>
    public double Tilt => Motion(_tilt);

    /// <summary>
    /// The buttons that drag the world. At first the left and the middle one. One finger counts as the left button: without that one here, left
    /// drags and drags with one finger are free for a tool (<see cref="PointerState.Dragged"/>). Two fingers always drag the world.
    /// </summary>
    public void BindPan(params InputButton[] buttons)
    {
        _panButtons = MaskOf(buttons);
        ResetPointer();
    }

    /// <summary>The buttons that turn and tilt the world. At first the right one. One that also pans only pans.</summary>
    public void BindTurn(params InputButton[] buttons)
    {
        _turnButtons = MaskOf(buttons);
        ResetPointer();
    }

    /// <summary>
    /// Shortens a movement from the start by the part that did not count as one yet. Returns false while it is no longer than that.
    /// </summary>
    internal static bool LeavesSlop(double x, double y, double slop, out double dx, out double dy)
    {
        double length = Math.Sqrt((x * x) + (y * y));
        double part = length > slop ? 1 - (slop / length) : 0;
        dx = x * part;
        dy = y * part;
        return length > slop;
    }

    internal bool LeftPans => (_panButtons & LeftMask) != 0;

    /// <summary>The pointer at its last place, doing nothing.</summary>
    private PointerState Idle(PointerOver over) =>
        _pointer with { Over = over, Down = false, Pressed = false, Clicked = false, Dragged = false };

    private double Motion(double value) => _capture || _menuOpen ? 0 : value;

    /// <summary>Forgets a press and a drag without a click.</summary>
    private void ResetPointer()
    {
        _pointer = Idle(PointerOver.None);
        _dragButton = 0;
        ClearMotion();
    }

    private void ClearMotion()
    {
        _panX = 0;
        _panY = 0;
        _pinch = 0;
        _turn = 0;
        _tilt = 0;
    }

    /// <summary>Last part of a frame, when the buttons are known.</summary>
    private void ReadPointer(IGameWindow window)
    {
        ClearMotion();
        if (_capture)
        {
            return;
        }

        if (_touchScreen)
        {
            PointerState pointer = Touch.Pointer;
            _pointer = pointer.Over == PointerOver.None ? Idle(PointerOver.None)
                : pointer.Pressed || pointer.Clicked ? pointer
                : pointer with { StartX = _pointer.StartX, StartY = _pointer.StartY };
            _panX = Touch.PanX;
            _panY = Touch.PanY;
            _pinch = Touch.Pinch;
            _turn = Touch.Turn;
            return;
        }

        ReadMouse(window);
    }

    private void ReadMouse(IGameWindow window)
    {
        (double x, double y) = window.MousePosition;
        double dx = x - _mouseX, dy = y - _mouseY;
        _mouseX = x;
        _mouseY = y;
        PointerOver over = !(x >= 0 && y >= 0 && x < window.Width && y < window.Height) ? PointerOver.None
            : _menuOpen || Touch.IsReserved((float)x, (float)y) ? PointerOver.Ui
            : PointerOver.World;
        UInt128 down = _down & ~Muted, wentDown = _pressed & ~Muted;
        bool pressed = false, clicked = false, dragged = false, owned = _dragButton != 0;
        if (_dragButton != 0)
        {
            if (_dragOnWorld)
            {
                Drag(x, y, dx, dy, (window as IDesktopWindow)?.DpiScale ?? 1);
            }

            dragged = _dragOnWorld && _dragMoved && _dragButton == LeftMask;
            if ((down & _dragButton) == 0 || (wentDown & _dragButton) != 0)
            {
                clicked = _dragOnWorld && !_dragMoved && _dragButton == LeftMask;
                _dragButton = 0;
            }
        }

        UInt128 begin = wentDown & (LeftMask | _panButtons | _turnButtons);
        if (_dragButton == 0 && begin != 0 && over != PointerOver.None)
        {
            UInt128 button = (begin & LeftMask) != 0 ? LeftMask : begin & (~begin + 1);
            _dragOnWorld = over == PointerOver.World;
            _dragMoved = false;
            _dragX = x;
            _dragY = y;
            pressed = _dragOnWorld && button == LeftMask;
            dragged &= !pressed;
            _dragButton = down & button;
            clicked |= pressed && _dragButton == 0; // Released in the same frame.
        }

        if (owned || _dragButton != 0 || clicked)
        {
            over = _dragOnWorld ? PointerOver.World : PointerOver.Ui;
        }

        _pinch = over == PointerOver.World ? _wheel * PinchPerNotch : 0;
        _pointer = new PointerState(x, y, over, _dragOnWorld && _dragButton == LeftMask, pressed, clicked)
        {
            Dragged = dragged,
            StartX = pressed ? x : _pointer.StartX,
            StartY = pressed ? y : _pointer.StartY,
        };
    }

    private void Drag(double x, double y, double dx, double dy, double scale)
    {
        if (!_dragMoved)
        {
            _dragMoved = LeavesSlop(x - _dragX, y - _dragY, ClickSlop * scale, out dx, out dy);
        }

        if ((_dragButton & _panButtons) != 0)
        {
            _panX = dx;
            _panY = dy;
        }
        else if ((_dragButton & _turnButtons) != 0)
        {
            _turn = -dx * RadiansPerPixel / scale;
            _tilt = dy * RadiansPerPixel / scale;
        }
    }
}
