using System;
using RedStrata.Platform;

namespace RedStrata.App.Touch;

/// <summary>
/// The on-screen controls of a touch window, reached through <see cref="InputMap.Touch"/>: a floating stick, a look area and buttons. They
/// press keys and mouse buttons, so the actions of the game need no touch code. A finger belongs to the control it came down on until it is
/// lifted. A finger in a reserved area or on no control is left to the UI. Everything is released on a focus loss, and all but the
/// <see cref="TouchButton.InMenu"/> buttons when a menu opens. Main thread only.
/// <para>
/// A new instance has the stick on W, S, A and D, a tap on the look area for the right mouse button, a hold for the left one, a jump button
/// on <see cref="Key.Space"/> and a menu button on <see cref="Key.Escape"/>.
/// </para>
/// </summary>
public sealed partial class TouchControls
{
    private const int MaxFingers = 10;
    private const int MaxButtons = 16;
    private const int MaxReserved = 32;

    /// <summary>Smallest width and height of a button, and the smallest it gets on screen when <see cref="Size"/> is below 1.</summary>
    private const float MinButton = 56;
    private const float MinButtonOnScreen = 48;

    /// <summary>Part of the window width on the stick side where the stick starts.</summary>
    private const float StickZone = 0.4f;
    private const float StickRadius = 60;
    private const float StickRestMargin = 40;
    private const float DeadZone = 0.15f;

    /// <summary>Stick travel, in radii, that presses the sprint button when it points ahead.</summary>
    private const float SprintReach = 1.4f;

    /// <summary>sin(22.5 degrees): a direction counts in three of the eight sectors.</summary>
    private const double DirectionThreshold = 0.38;

    /// <summary>A finger that moved less, in dp, still taps or holds.</summary>
    private const float Slop = 10;

    /// <summary>Extra margin in dp around a button that still hits it.</summary>
    private const float HitMargin = 6;

    /// <summary>Mouse counts per dp of finger travel. With 0.0025 radians per count a swipe of 500 dp turns about half around.</summary>
    private const double LookPerDp = 2.5;

    private enum Role : byte
    {
        Stick,
        Look,
        Button,

        /// <summary>On the world of a game with a free cursor.</summary>
        World,
    }

    private struct Finger
    {
        public bool Used;
        public bool Seen;
        public Role Role;
        public int Id;
        public int Button;
        public float StartX;
        public float StartY;
        public float X;
        public float Y;
        public double StartTime;
        public bool Fresh;
        public bool Moved;
        public bool Holding;
        public bool Flipped;

        /// <summary>Motion of this frame and state, for <see cref="Role.World"/>.</summary>
        public float DX;
        public float DY;
        public TouchPhase Phase;

        /// <summary>It was one of two, so it cannot click or hold any more.</summary>
        public bool Spent;
    }

    private static readonly TouchButton MenuButton =
        new("Menu", Key.Escape, TouchAnchor.TopRight, new TouchRect(12, 12, MinButton, MinButton));

    private readonly InputMap _map;
    private readonly Finger[] _fingers = new Finger[MaxFingers];
    private readonly TouchButton[] _buttons = new TouchButton[MaxButtons];
    private readonly bool[] _toggled = new bool[MaxButtons];
    private readonly (float X, float Y, float W, float H)[] _reserved = new (float, float, float, float)[MaxReserved];
    private ITouchWindow? _window;
    private int _buttonCount;
    private int _reservedCount;
    private bool _enabled = true;
    private float _opacity = 1;
    private float _size = 1;
    private float _lookSensitivity = 1;
    private bool _leftHanded;
    private UInt128 _stickForward;
    private UInt128 _stickBack;
    private UInt128 _stickLeft;
    private UInt128 _stickRight;
    private UInt128 _stickSprint;
    private UInt128 _stickDown;
    private UInt128 _tap;
    private UInt128 _hold;
    private double _holdSeconds = 0.25;

    internal TouchControls(InputMap map)
    {
        _map = map;
        SetStick(Key.W, Key.S, Key.A, Key.D);
        SetLook(MouseButton.Right, MouseButton.Left);
        Add(new TouchButton("Jump", Key.Space, TouchAnchor.BottomRight, new TouchRect(32, 48, 88, 88)));
        Add(MenuButton);
    }

    /// <summary>The window has a touch screen. Known from the first frame on, not yet in <see cref="GameApp.OnLoad"/>.</summary>
    public bool Available => _window is not null;

    /// <summary>False: no controls are drawn and no finger is taken.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value)
            {
                ReleaseAll();
            }
        }
    }

    /// <summary>0 to 1, for drawing only: invisible controls still work.</summary>
    public float Opacity
    {
        get => _opacity;
        set => _opacity = float.IsNaN(value) ? _opacity : Math.Clamp(value, 0, 1);
    }

    /// <summary>Scale of the buttons, their margins and the stick, 0.7 to 1.5.</summary>
    public float Size
    {
        get => _size;
        set => _size = float.IsNaN(value) ? _size : Math.Clamp(value, 0.7f, 1.5f);
    }

    /// <summary>Scale of the camera motion of the look area, 0.1 to 10.</summary>
    public float LookSensitivity
    {
        get => _lookSensitivity;
        set => _lookSensitivity = float.IsNaN(value) ? _lookSensitivity : Math.Clamp(value, 0.1f, 10f);
    }

    /// <summary>Mirrors the layout: stick on the right, buttons on the other side.</summary>
    public bool LeftHanded
    {
        get => _leftHanded;
        set
        {
            if (value != _leftHanded)
            {
                _leftHanded = value;
                ReleaseAll();
            }
        }
    }

    /// <summary>Stick to the right, -1 to 1, without the dead zone. 0 while no finger is on the stick.</summary>
    public double MoveX { get; private set; }

    /// <summary>Stick ahead (up on the screen), like <see cref="MoveX"/>.</summary>
    public double MoveY { get; private set; }

    /// <summary>Virtual buttons that are down in this frame.</summary>
    internal UInt128 Down { get; private set; }

    /// <summary>Virtual buttons that went down in this frame.</summary>
    internal UInt128 Pressed { get; private set; }

    /// <summary>Camera motion of this frame in mouse counts.</summary>
    internal double LookX { get; private set; }

    internal double LookY { get; private set; }

    private bool HasStick => (_stickForward | _stickBack | _stickLeft | _stickRight) != 0;

    /// <summary>
    /// The buttons the stick presses; <paramref name="sprint"/> when it is pushed far ahead, beyond its ring. Buttons of
    /// <see cref="Key.None"/> for all four directions remove the stick.
    /// </summary>
    public void SetStick(InputButton forward, InputButton back, InputButton left, InputButton right, InputButton? sprint = null)
    {
        ReleaseAll();
        _stickForward = forward.Mask;
        _stickBack = back.Mask;
        _stickLeft = left.Mask;
        _stickRight = right.Mask;
        _stickSprint = sprint?.Mask ?? 0;
    }

    /// <summary>
    /// Gestures of the look area, and of the world in a game with a free cursor. A tap is one press of <paramref name="tap"/>; a finger that rests for <paramref name="holdSeconds"/> holds
    /// <paramref name="hold"/> down until it is lifted, also while it then moves. Null switches a gesture off.
    /// </summary>
    public void SetLook(InputButton? tap, InputButton? hold, double holdSeconds = 0.25)
    {
        if (!(holdSeconds > 0 && double.IsFinite(holdSeconds)))
        {
            throw new ArgumentOutOfRangeException(nameof(holdSeconds), holdSeconds, "The time must be above 0.");
        }

        ReleaseAll();
        _tap = tap?.Mask ?? 0;
        _hold = hold?.Mask ?? 0;
        _holdSeconds = holdSeconds;
    }

    /// <summary>Adds a button, at most 16. A later button lies over an earlier one.</summary>
    public void Add(TouchButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        ArgumentNullException.ThrowIfNull(button.Label);
        TouchRect area = button.Area;
        if (!(float.IsFinite(area.X) && float.IsFinite(area.Y) && float.IsFinite(area.W) && float.IsFinite(area.H)
            && area.W >= MinButton && area.H >= MinButton))
        {
            throw new ArgumentException($"A button is finite and at least {MinButton} dp wide and high.", nameof(button));
        }

        if (button.Anchor > TouchAnchor.TopRight)
        {
            throw new ArgumentException("Unknown anchor.", nameof(button));
        }

        if (_buttonCount == MaxButtons)
        {
            throw new InvalidOperationException($"There are at most {MaxButtons} touch buttons.");
        }

        ReleaseAll();
        _buttons[_buttonCount++] = button;
    }

    /// <summary>Removes all buttons. The stick and the look gestures stay.</summary>
    public void Clear()
    {
        ReleaseAll();
        Array.Clear(_buttons);
        _buttonCount = 0;
    }

    /// <summary>Forgets the reserved areas. Call it before the <see cref="Reserve"/> calls of a frame.</summary>
    public void BeginReserve() => _reservedCount = 0;

    /// <summary>
    /// A rectangle in window pixels that belongs to the UI of the game, such as a hotbar: a finger that comes down there is not taken, and
    /// <see cref="InputMap.Pointer"/> is over the UI there, also with a mouse. It stays until the next <see cref="BeginReserve"/>. At most 32.
    /// </summary>
    public void Reserve(float x, float y, float w, float h)
    {
        if (_reservedCount == MaxReserved)
        {
            throw new InvalidOperationException($"There are at most {MaxReserved} reserved areas. Call BeginReserve every frame.");
        }

        _reserved[_reservedCount++] = (x, y, w, h);
    }

    internal void Attach(ITouchWindow? window)
    {
        ReleaseAll();
        _window = window;
    }

    /// <summary>Lets go of every finger. A finger that stays on the screen does nothing until it is lifted.</summary>
    internal void ReleaseAll()
    {
        Array.Clear(_fingers);
        Array.Clear(_toggled);
        _stickDown = 0;
        Down = 0;
        Pressed = 0;
        LookX = 0;
        LookY = 0;
        MoveX = 0;
        MoveY = 0;
        _pair = false;
        ClearPointer();
    }

    /// <summary>A menu opened: lets go of all but the <see cref="TouchButton.InMenu"/> buttons. Returns what is not down any more.</summary>
    internal UInt128 ReleaseForMenu()
    {
        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && (_fingers[i].Role != Role.Button || !_buttons[_fingers[i].Button].InMenu))
            {
                _fingers[i] = default;
            }
        }

        for (int i = 0; i < _buttonCount; i++)
        {
            _toggled[i] &= _buttons[i].InMenu;
        }

        _stickDown = 0;
        MoveX = 0;
        MoveY = 0;
        LookX = 0;
        LookY = 0;
        _pair = false;
        ClearPointer();
        UInt128 before = Down;
        Down = HeldButtons();
        Pressed &= Down;
        return before & ~Down;
    }

    /// <summary>The analog value of the stick, if it is in use and the two actions are opposite directions of it.</summary>
    internal bool TryGetAxis(UInt128 positive, UInt128 negative, out double value)
    {
        value = 0;
        if (MoveX == 0 && MoveY == 0)
        {
            return false;
        }

        if ((positive & _stickRight) != 0 && (negative & _stickLeft) != 0)
        {
            value = MoveX;
        }
        else if ((positive & _stickLeft) != 0 && (negative & _stickRight) != 0)
        {
            value = -MoveX;
        }
        else if ((positive & _stickForward) != 0 && (negative & _stickBack) != 0)
        {
            value = MoveY;
        }
        else if ((positive & _stickBack) != 0 && (negative & _stickForward) != 0)
        {
            value = -MoveY;
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>Reads the touches of the last pump.</summary>
    internal void Update()
    {
        Pressed = 0;
        LookX = 0;
        LookY = 0;
        if (_window is not { } window || !_enabled || window.Width <= 0 || window.Height <= 0)
        {
            ReleaseAll();
            return;
        }

        bool menu = _map.InMenu;
        if (menu)
        {
            ReleaseForMenu();
        }

        for (int i = 0; i < MaxFingers; i++)
        {
            _fingers[i].Seen = false;
        }

        float density = Density(window);
        double now = window.TimeSeconds;
        foreach (TouchPoint touch in window.Touches)
        {
            int index = Find(touch.Id);
            if (touch.Phase == TouchPhase.Began)
            {
                if (index >= 0)
                {
                    _fingers[index] = default; // The id is in use again, so the old finger was lifted.
                }

                index = Take(window, touch, density, menu);
            }

            if (index >= 0)
            {
                Track(index, touch, density, now);
            }
        }

        // A finger that the window dropped without an end, for example over a suspension.
        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && !_fingers[i].Seen)
            {
                _fingers[i] = default;
            }
        }

        ReadWorld(density, now);
        UInt128 stick = ReadStick(density);
        Pressed |= stick & ~_stickDown;
        _stickDown = stick;
        Down = HeldButtons() | Pressed; // A tap is down for the frame it is reported in.
    }

    private static float Density(ITouchWindow window)
    {
        float density = window.Density;
        return density > 0 && float.IsFinite(density) ? Math.Clamp(density, 0.5f, 8f) : 1;
    }

    private UInt128 HeldButtons()
    {
        UInt128 down = _stickDown;
        for (int i = 0; i < MaxFingers; i++)
        {
            ref readonly Finger finger = ref _fingers[i];
            if (!finger.Used)
            {
                continue;
            }

            if (finger.Role == Role.Button && !_buttons[finger.Button].Toggle)
            {
                down |= _buttons[finger.Button].Button.Mask;
            }
            else if (finger.Holding)
            {
                down |= _hold;
            }
        }

        for (int i = 0; i < _buttonCount; i++)
        {
            if (_toggled[i])
            {
                down |= _buttons[i].Button.Mask;
            }
        }

        return down;
    }

    private int Find(int id)
    {
        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && _fingers[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private bool Has(Role role)
    {
        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && _fingers[i].Role == role)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gives a new finger to the control under it. Returns its index, or -1 when it is left to the UI.</summary>
    private int Take(ITouchWindow window, in TouchPoint touch, float density, bool menu)
    {
        float x = touch.StartX, y = touch.StartY;
        if (touch.Claimed || IsReserved(x, y))
        {
            return -1;
        }

        int button = HitButton(window, density, x, y, menu);
        Role role;
        if (button >= 0)
        {
            role = Role.Button;
        }
        else
        {
            if (menu)
            {
                return -1;
            }

            bool stickSide = HasStick && (_leftHanded ? x > window.Width * (1 - StickZone) : x < window.Width * StickZone);
            role = stickSide ? Role.Stick : _map.CaptureMouse ? Role.Look : Role.World;
            if (role == Role.World ? CountWorld() == 2 : Has(role))
            {
                return -1;
            }
        }

        for (int i = 0; i < MaxFingers; i++)
        {
            if (!_fingers[i].Used)
            {
                _fingers[i] = new Finger
                {
                    Used = true,
                    Fresh = true,
                    Role = role,
                    Id = touch.Id,
                    Button = button,
                    StartX = x,
                    StartY = y,
                    X = x,
                    Y = y,
                    StartTime = touch.StartTime,
                };
                window.ClaimTouch(touch.Id);
                if (role == Role.Button)
                {
                    Press(i);
                }

                return i;
            }
        }

        return -1;
    }

    private void Press(int index)
    {
        int button = _fingers[index].Button;
        if (_buttons[button].Toggle)
        {
            _toggled[button] = !_toggled[button];
            _fingers[index].Flipped = true;
            if (!_toggled[button])
            {
                return;
            }
        }

        Pressed |= _buttons[button].Button.Mask;
    }

    private void Track(int index, in TouchPoint touch, float density, double now)
    {
        ref Finger finger = ref _fingers[index];
        finger.Seen = true;
        float dx = touch.X - finger.X, dy = touch.Y - finger.Y;
        finger.X = touch.X;
        finger.Y = touch.Y;
        if (finger.Role == Role.World)
        {
            // ReadWorld needs all fingers of the frame, and may have let a new one wait.
            (finger.DX, finger.DY) = finger.Fresh ? (touch.X - finger.StartX, touch.Y - finger.StartY) : (dx, dy);
            finger.Phase = touch.Phase;
            return;
        }

        bool fresh = finger.Fresh;
        finger.Fresh = touch.Phase == TouchPhase.Began;

        if (finger.Role == Role.Look && touch.Phase != TouchPhase.Cancelled)
        {
            float fromX = touch.X - finger.StartX, fromY = touch.Y - finger.StartY, slop = Slop * density;
            if (finger.Moved)
            {
                LookX += dx / density * LookPerDp * _lookSensitivity;
                LookY += dy / density * LookPerDp * _lookSensitivity;
            }
            else
            {
                finger.Moved = (fromX * fromX) + (fromY * fromY) > slop * slop;
            }

            bool brief = now - finger.StartTime < _holdSeconds || (fresh && touch.Phase == TouchPhase.Ended);
            if (touch.Phase == TouchPhase.Ended)
            {
                if (!finger.Moved && !finger.Holding && brief)
                {
                    Pressed |= _tap;
                }
            }
            else if (!finger.Moved && !finger.Holding && !brief && _hold != 0)
            {
                finger.Holding = true;
                Pressed |= _hold;
            }
        }

        if (touch.Phase is TouchPhase.Ended or TouchPhase.Cancelled)
        {
            if (touch.Phase == TouchPhase.Cancelled && finger.Flipped)
            {
                _toggled[finger.Button] = !_toggled[finger.Button];
            }

            finger = default;
            finger.Seen = true;
        }
    }

    /// <summary>Sets <see cref="MoveX"/> and <see cref="MoveY"/> and returns the buttons the stick holds.</summary>
    private UInt128 ReadStick(float density)
    {
        MoveX = 0;
        MoveY = 0;
        for (int i = 0; i < MaxFingers; i++)
        {
            ref readonly Finger finger = ref _fingers[i];
            if (!finger.Used || finger.Role != Role.Stick)
            {
                continue;
            }

            double radius = StickRadius * density * _size;
            double x = (finger.X - finger.StartX) / radius, y = (finger.StartY - finger.Y) / radius;
            double length = Math.Sqrt((x * x) + (y * y));
            if (!(length > DeadZone))
            {
                return 0;
            }

            double nx = x / length, ny = y / length;
            double amount = Math.Min((length - DeadZone) / (1 - DeadZone), 1);
            MoveX = nx * amount;
            MoveY = ny * amount;
            UInt128 down = 0;
            down |= nx > DirectionThreshold ? _stickRight : 0;
            down |= nx < -DirectionThreshold ? _stickLeft : 0;
            down |= ny > DirectionThreshold ? _stickForward : 0;
            down |= ny < -DirectionThreshold ? _stickBack : 0;
            down |= length >= SprintReach && ny > 1 - DirectionThreshold ? _stickSprint : 0;
            return down;
        }

        return 0;
    }

    internal bool IsReserved(float x, float y)
    {
        for (int i = 0; i < _reservedCount; i++)
        {
            (float left, float top, float w, float h) = _reserved[i];
            if (x >= left && x < left + w && y >= top && y < top + h)
            {
                return true;
            }
        }

        return false;
    }

    private int HitButton(ITouchWindow window, float density, float x, float y, bool menu)
    {
        float margin = HitMargin * density;
        for (int i = _buttonCount - 1; i >= 0; i--)
        {
            if (menu && !_buttons[i].InMenu)
            {
                continue;
            }

            (float left, float top, float w, float h) = Place(window, density, _buttons[i]);
            if (x >= left - margin && x < left + w + margin && y >= top - margin && y < top + h + margin)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Where a button is, in window pixels.</summary>
    private (float Left, float Top, float W, float H) Place(ITouchWindow window, float density, TouchButton button)
    {
        SafeInsets safe = window.SafeArea;
        TouchRect area = button.Area;
        float scale = density * _size, smallest = MinButtonOnScreen * density;
        float w = Math.Max(area.W * scale, smallest), h = Math.Max(area.H * scale, smallest);
        bool right = (button.Anchor is TouchAnchor.BottomRight or TouchAnchor.TopRight) != _leftHanded;
        bool bottom = button.Anchor is TouchAnchor.BottomLeft or TouchAnchor.BottomRight;
        float left = right ? window.Width - safe.Right - (area.X * scale) - w : safe.Left + (area.X * scale);
        float top = bottom ? window.Height - safe.Bottom - (area.Y * scale) - h : safe.Top + (area.Y * scale);
        return (left, top, w, h);
    }
}
