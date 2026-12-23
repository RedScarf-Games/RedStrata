using System;
using RedStrata.App.Touch;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class TouchTests
{
    /// <summary>
    /// A touch screen of 1000 by 500 pixels at density 1. A finger that is put down, moved or lifted shows at the next pump, and an ended one
    /// stays for that frame only. Allocates nothing per frame.
    /// </summary>
    internal sealed class TouchWindow : ITouchWindow
    {
        private readonly TouchPoint[] _points = new TouchPoint[10];
        private readonly TouchPoint[] _next = new TouchPoint[10];
        private int _count;
        private int _nextCount;

        public int Width { get; set; } = 1000;

        public int Height { get; set; } = 500;

        public float Density { get; set; } = 1;

        public SafeInsets SafeArea { get; set; }

        public float KeyboardInset => 0;

        public bool TextInputActive { get; set; }

        public bool Focused { get; set; } = true;

        public bool CloseRequested => false;

        public double TimeSeconds { get; set; } = 10;

        public bool MouseCaptured { get; set; }

        public (double X, double Y) MouseDelta => default;

        public (double X, double Y) MousePosition => default;

        public double WheelDelta => 0;

        public ReadOnlySpan<TouchPoint> Touches => _points.AsSpan(0, _count);

        public void ClaimTouch(int id)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_points[i].Id == id)
                {
                    _points[i] = _points[i] with { Claimed = true };
                }
            }

            for (int i = 0; i < _nextCount; i++)
            {
                if (_next[i].Id == id)
                {
                    _next[i] = _next[i] with { Claimed = true };
                }
            }
        }

        public bool Claimed(int id)
        {
            foreach (TouchPoint point in Touches)
            {
                if (point.Id == id)
                {
                    return point.Claimed;
                }
            }

            throw new InvalidOperationException("No such touch.");
        }

        public void Down(int id, float x, float y) =>
            _next[_nextCount++] = new TouchPoint(id, TouchPhase.Began, x, y, x, y, TimeSeconds, false);

        public void Move(int id, float x, float y) => _next[Index(id)] = _next[Index(id)] with { X = x, Y = y };

        public void Up(int id) => _next[Index(id)] = _next[Index(id)] with { Phase = TouchPhase.Ended };

        public void Cancel(int id) => _next[Index(id)] = _next[Index(id)] with { Phase = TouchPhase.Cancelled };

        /// <summary>The window forgets a finger without ending it.</summary>
        public void Drop(int id)
        {
            int index = Index(id);
            Array.Copy(_next, index + 1, _next, index, --_nextCount - index);
        }

        public void PumpEvents()
        {
            Array.Copy(_next, _points, _nextCount);
            _count = _nextCount;
            int kept = 0;
            for (int i = 0; i < _nextCount; i++)
            {
                if (_next[i].Phase is TouchPhase.Began or TouchPhase.Held)
                {
                    _next[kept++] = _next[i] with { Phase = TouchPhase.Held };
                }
            }

            _nextCount = kept;
        }

        public void SwapBuffers()
        {
        }

        public void SetTitle(string title)
        {
        }

        public bool IsKeyDown(Key key) => false;

        public bool WasKeyPressed(Key key) => false;

        public bool IsMouseDown(MouseButton button) => false;

        public bool WasMousePressed(MouseButton button) => false;

        public int ReadTypedChars(Span<char> output) => 0;

        public IntPtr GetProcAddress(string name) => 0;

        public void Dispose()
        {
        }

        private int Index(int id)
        {
            for (int i = _nextCount - 1; i >= 0; i--)
            {
                if (_next[i].Id == id)
                {
                    return i;
                }
            }

            throw new InvalidOperationException("No such touch.");
        }
    }

    // With density 1 and 1000 x 500: the jump button covers 880..968 x 364..452, the menu button 932..988 x 12..68.
    private const float JumpX = 924, JumpY = 408, MenuX = 960, MenuY = 40;

    private sealed class Rig
    {
        public Rig(bool captureMouse = true)
        {
            Ahead = Input.Bind(Key.W);
            Back = Input.Bind(Key.S);
            Left = Input.Bind(Key.A);
            Right = Input.Bind(Key.D);
            Jump = Input.Bind(Key.Space);
            Dig = Input.Bind(MouseButton.Left);
            Build = Input.Bind(MouseButton.Right);
            Menu = Input.BindAlways(Key.Escape);
            Sprint = Input.Bind(Key.LeftControl);
            Input.CaptureMouse = captureMouse;
            Input.Attach(Window, false);
        }

        public TouchWindow Window { get; } = new();

        public InputMap Input { get; } = new();

        public TouchControls Touch => Input.Touch;

        public InputAction Ahead { get; }
        public InputAction Back { get; }
        public InputAction Left { get; }
        public InputAction Right { get; }
        public InputAction Jump { get; }
        public InputAction Dig { get; }
        public InputAction Build { get; }
        public InputAction Menu { get; }
        public InputAction Sprint { get; }

        public bool Frame(double seconds = 0.02, bool escapeQuits = false)
        {
            Window.TimeSeconds += seconds;
            Window.PumpEvents();
            return Input.BeginFrame(escapeQuits);
        }
    }

    [Test]
    public void TheStickFloatsWhereTheFingerLands()
    {
        var r = new Rig();
        r.Frame();
        Assert.True(r.Touch.Available && r.Input.MouseCaptured);
        r.Window.Down(1, 200, 300);
        r.Frame();
        Assert.True(r.Window.Claimed(1));
        Assert.False(r.Ahead.Held);
        r.Window.Move(1, 200, 240); // One radius ahead.
        r.Frame();
        Assert.True(r.Ahead.Held && r.Ahead.Pressed);
        Assert.False(r.Back.Held || r.Left.Held || r.Right.Held || r.Sprint.Held);
        Assert.Near(1, r.Input.AxisValue(r.Ahead, r.Back), 1e-6);
        Assert.Near(-1, r.Input.AxisValue(r.Back, r.Ahead), 1e-6);
        Assert.Near(0, r.Input.AxisValue(r.Right, r.Left), 1e-6);
        r.Frame();
        Assert.True(r.Ahead.Held);
        Assert.False(r.Ahead.Pressed);

        r.Window.Move(1, 233, 300); // Part of the way to the right: analog, and the digital direction is down.
        r.Frame();
        Assert.True(r.Right.Held && !r.Ahead.Held);
        Assert.Near((33.0 / 60 - 0.15) / 0.85, r.Input.AxisValue(r.Right, r.Left), 1e-6);
        Assert.Equal(1.0, InputMap.Axis(r.Right, r.Left));

        r.Window.Move(1, 140, 360); // Back and to the left.
        r.Frame();
        Assert.True(r.Back.Held && r.Left.Held);
        r.Window.Move(1, 205, 300); // In the dead zone.
        r.Frame();
        Assert.False(r.Back.Held || r.Left.Held || r.Right.Held);
        Assert.Equal(0.0, r.Touch.MoveX);
        r.Window.Up(1);
        r.Frame();
        Assert.False(r.Ahead.Held);
    }

    [Test]
    public void PushingFarAheadSprints()
    {
        var r = new Rig();
        r.Touch.SetStick(Key.W, Key.S, Key.A, Key.D, Key.LeftControl);
        r.Frame();
        r.Window.Down(1, 200, 300);
        r.Frame();
        r.Window.Move(1, 200, 225);
        r.Frame();
        Assert.False(r.Sprint.Held);
        r.Window.Move(1, 200, 200);
        r.Frame();
        Assert.True(r.Sprint.Held && r.Ahead.Held);
    }

    [Test]
    public void ADragOnTheLookAreaTurnsAndNeitherTapsNorHolds()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(3, 600, 200);
        r.Frame();
        r.Window.Move(3, 620, 200); // Past the slop.
        r.Frame();
        Assert.Equal(0.0, r.Input.LookX);
        r.Window.Move(3, 624, 190);
        r.Frame(1);
        Assert.Equal(10.0, r.Input.LookX);
        Assert.Equal(-25.0, r.Input.LookY);
        Assert.False(r.Dig.Held);
        r.Window.Up(3);
        r.Frame();
        Assert.False(r.Build.Pressed);
        Assert.Equal(0.0, r.Input.LookX);
    }

    [Test]
    public void LookScalesWithDensityAndSensitivity()
    {
        var r = new Rig();
        r.Window.Density = 2;
        r.Touch.LookSensitivity = 2;
        r.Frame();
        r.Window.Down(1, 600, 200);
        r.Frame();
        r.Window.Move(1, 700, 200);
        r.Frame();
        r.Window.Move(1, 720, 200);
        r.Frame();
        Assert.Equal(50.0, r.Input.LookX);
    }

    [Test]
    public void ATapUsesOnceAndAHoldDigsUntilTheFingerLifts()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, 600, 200);
        r.Frame();
        Assert.False(r.Build.Held || r.Dig.Held);
        r.Window.Up(1);
        r.Frame();
        Assert.True(r.Build.Pressed && r.Build.Held);
        Assert.False(r.Dig.Held);
        r.Frame();
        Assert.False(r.Build.Held || r.Build.Pressed);

        r.Window.Down(1, 600, 200);
        r.Frame();
        r.Frame(0.3);
        Assert.True(r.Dig.Pressed && r.Dig.Held);
        r.Window.Move(1, 700, 200); // Aiming on while digging.
        r.Frame();
        r.Window.Move(1, 710, 200);
        r.Frame();
        Assert.True(r.Dig.Held && !r.Dig.Pressed);
        Assert.Equal(25.0, r.Input.LookX);
        r.Window.Up(1);
        r.Frame();
        Assert.False(r.Dig.Held || r.Build.Pressed);
    }

    [Test]
    public void ATapOverASlowFrameStillCounts()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, 600, 200);
        r.Frame();
        r.Window.Up(1);
        r.Frame(0.5);
        Assert.True(r.Build.Pressed);
    }

    [Test]
    public void ASwitchedOffGestureDoesNothing()
    {
        var r = new Rig();
        r.Touch.SetLook(null, null);
        r.Frame();
        r.Window.Down(1, 600, 200);
        r.Frame();
        r.Frame(1);
        r.Window.Up(1);
        r.Frame();
        Assert.False(r.Dig.Held || r.Build.Held);
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Touch.SetLook(null, null, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Touch.SetLook(null, null, double.NaN));
    }

    [Test]
    public void ButtonsAndSeveralFingersWorkAtOnce()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, 200, 300);
        r.Window.Down(2, 600, 200);
        r.Window.Down(3, JumpX, JumpY);
        r.Frame();
        Assert.True(r.Jump.Pressed && r.Jump.Held);
        r.Window.Move(1, 200, 200);
        r.Window.Move(2, 640, 200);
        r.Frame();
        r.Window.Move(2, 650, 200);
        r.Frame();
        Assert.True(r.Ahead.Held && r.Jump.Held);
        Assert.False(r.Jump.Pressed);
        Assert.Equal(25.0, r.Input.LookX);
        r.Window.Up(3);
        r.Frame();
        Assert.False(r.Jump.Held);
        Assert.True(r.Ahead.Held);
    }

    [Test]
    public void AFingerBelongsToTheControlItBeganOn()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, JumpX, JumpY);
        r.Frame();
        r.Window.Move(1, 100, 300); // Onto the stick side.
        r.Frame();
        Assert.True(r.Jump.Held);
        Assert.False(r.Ahead.Held || r.Left.Held);
        Assert.Equal(0.0, r.Input.LookX);

        r.Window.Down(2, 600, 200);
        r.Frame();
        r.Window.Move(2, JumpX, JumpY);
        r.Frame();
        r.Window.Up(1);
        r.Frame();
        Assert.False(r.Jump.Held); // The look finger over the button does not press it.
    }

    [Test]
    public void OneFingerForTheStickAndOneForLooking()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, 200, 300);
        r.Window.Down(2, 600, 200);
        r.Window.Down(3, 100, 300);
        r.Window.Down(4, 700, 200);
        r.Frame();
        Assert.True(r.Window.Claimed(1) && r.Window.Claimed(2));
        Assert.False(r.Window.Claimed(3) || r.Window.Claimed(4));
    }

    [Test]
    public void ReservedAreasAndClaimedTouchesAreLeftToTheUi()
    {
        var r = new Rig();
        r.Touch.BeginReserve();
        r.Touch.Reserve(300, 440, 400, 60);
        r.Touch.Reserve(880, 364, 90, 90); // Also over a button.
        r.Frame();
        r.Window.Down(1, 500, 470);
        r.Window.Down(2, JumpX, JumpY);
        r.Frame();
        Assert.False(r.Window.Claimed(1) || r.Window.Claimed(2) || r.Jump.Held);
        r.Window.Up(1);
        r.Window.Up(2);
        r.Frame();
        Assert.False(r.Build.Pressed);
        r.Touch.BeginReserve();
        r.Window.Down(1, JumpX, JumpY);
        r.Frame();
        Assert.True(r.Jump.Held);
    }

    [Test]
    public void ACancelReleasesAndTriggersNothing()
    {
        var r = new Rig();
        r.Touch.Add(new TouchButton("Sneak", Key.LeftControl, TouchAnchor.BottomLeft, new TouchRect(500, 10, 60, 60)) { Toggle = true });
        r.Frame();
        r.Window.Down(1, 600, 200);
        r.Window.Down(2, JumpX, JumpY);
        r.Window.Down(3, 200, 300);
        r.Window.Down(4, 530, 460);
        r.Frame();
        r.Window.Move(3, 200, 200);
        r.Frame();
        Assert.True(r.Jump.Held && r.Ahead.Held && r.Sprint.Held);
        for (int id = 1; id <= 4; id++)
        {
            r.Window.Cancel(id);
        }

        r.Frame();
        Assert.False(r.Jump.Held || r.Ahead.Held || r.Build.Held || r.Dig.Held || r.Sprint.Held);
    }

    [Test]
    public void ADroppedOrReusedFingerDoesNotStick()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, JumpX, JumpY);
        r.Frame();
        r.Window.Drop(1);
        r.Frame();
        Assert.False(r.Jump.Held);

        r.Window.Down(1, JumpX, JumpY);
        r.Frame();
        r.Window.Drop(1);
        r.Window.Down(1, 600, 200); // The same id, and the end of the first finger was never seen.
        r.Frame();
        Assert.False(r.Jump.Held);
    }

    [Test]
    public void AToggleStaysUntilTappedAgain()
    {
        var r = new Rig();
        r.Touch.Add(new TouchButton("Run", Key.LeftControl, TouchAnchor.BottomLeft, new TouchRect(500, 10, 60, 60)) { Toggle = true });
        r.Frame();
        r.Window.Down(1, 530, 460);
        r.Frame();
        r.Window.Up(1);
        r.Frame();
        r.Frame();
        Assert.True(r.Sprint.Held && !r.Sprint.Pressed);
        r.Window.Down(1, 530, 460);
        r.Frame();
        Assert.False(r.Sprint.Held);
    }

    [Test]
    public void AMenuReleasesAllButItsOwnButtons()
    {
        var r = new Rig();
        r.Touch.Add(new TouchButton("Run", Key.LeftControl, TouchAnchor.BottomLeft, new TouchRect(500, 10, 60, 60)) { Toggle = true });
        r.Touch.Add(new TouchButton("Back", Key.Backspace, TouchAnchor.TopLeft, new TouchRect(10, 10, 60, 60)) { InMenu = true });
        InputAction back = r.Input.BindAlways(Key.Backspace);
        r.Frame();
        r.Window.Down(1, 200, 300);
        r.Window.Down(2, 530, 460);
        r.Window.Down(3, JumpX, JumpY);
        r.Frame();
        r.Window.Move(1, 200, 200);
        r.Frame();
        InputAction jumpAlways = r.Input.BindAlways(Key.Space);
        r.Input.MenuOpen = true;
        Assert.False(jumpAlways.Held);
        Assert.Equal(0.0, r.Touch.MoveY);
        Assert.False(r.Input.MouseCaptured);

        r.Window.Down(4, 40, 40);
        r.Window.Down(5, 600, 200);
        r.Window.Down(6, JumpX, JumpY);
        r.Frame();
        Assert.True(back.Pressed);
        Assert.False(r.Window.Claimed(5) || r.Window.Claimed(6) || jumpAlways.Held);
        r.Input.MenuOpen = false;
        r.Window.Up(4);
        r.Window.Up(5);
        r.Frame();
        Assert.True(r.Input.MouseCaptured);
        Assert.False(r.Jump.Held || r.Ahead.Held || r.Sprint.Held || r.Build.Pressed || back.Held);
    }

    [Test]
    public void TheMenuButtonOpensAMenuOnce()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, MenuX, MenuY);
        Assert.False(r.Frame());
        Assert.True(r.Menu.Pressed);
        r.Input.MenuOpen = true;
        r.Frame();
        Assert.False(r.Menu.Pressed || r.Menu.Held);
    }

    [Test]
    public void OneEscapeQuits()
    {
        var r = new Rig();
        r.Frame(escapeQuits: true);
        r.Window.Down(1, MenuX, MenuY);
        Assert.True(r.Frame(escapeQuits: true));
    }

    [Test]
    public void AFocusLossReleasesAndTheMouseComesBackWithoutATouch()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, JumpX, JumpY);
        r.Frame();
        r.Window.Focused = false;
        r.Frame();
        Assert.False(r.Jump.Held || r.Input.MouseCaptured);
        r.Window.Focused = true;
        r.Frame();
        Assert.True(r.Input.MouseCaptured);
        Assert.False(r.Jump.Held); // The finger that stayed does nothing.
    }

    [Test]
    public void ReleaseAllForASuspension()
    {
        var r = new Rig();
        r.Frame();
        r.Window.Down(1, JumpX, JumpY);
        r.Window.Down(2, 200, 300);
        r.Frame();
        r.Window.Move(2, 200, 200);
        r.Frame();
        r.Input.ReleaseAll();
        Assert.False(r.Jump.Held || r.Ahead.Held);
        r.Frame();
        Assert.False(r.Jump.Held || r.Ahead.Held);
    }

    [Test]
    public void TheLayoutKeepsInsideTheSafeAreaAndMirrors()
    {
        var r = new Rig();
        r.Window.SafeArea = new SafeInsets(100, 20, 50, 30);
        r.Frame();
        r.Window.Down(1, JumpX - 50, JumpY - 30);
        r.Frame();
        Assert.True(r.Jump.Held);
        r.Window.Up(1);
        r.Frame();

        r.Touch.LeftHanded = true;
        r.Window.Down(1, 100 + 76, JumpY - 30);
        r.Window.Down(2, 700, 200);
        r.Frame();
        Assert.True(r.Jump.Held);
        r.Window.Move(2, 700, 100);
        r.Frame();
        Assert.True(r.Ahead.Held);
    }

    [Test]
    public void WithoutButtonsOrStickAndDisabled()
    {
        var r = new Rig();
        r.Touch.Clear();
        r.Touch.SetStick(Key.None, Key.None, Key.None, Key.None);
        r.Frame();
        r.Window.Down(1, 100, 300); // All of the screen looks.
        r.Frame();
        r.Window.Up(1);
        r.Frame();
        Assert.True(r.Build.Pressed);
        r.Touch.Enabled = false;
        r.Window.Down(1, 600, 200);
        r.Frame();
        Assert.False(r.Window.Claimed(1));
    }

    [Test]
    public void BadButtonsAndTooManyAreRefused()
    {
        var controls = new InputMap().Touch;
        TouchButton Button(float w, float x = 0) => new("b", Key.E, TouchAnchor.TopLeft, new TouchRect(x, 0, w, 60));
        Assert.False(controls.Available);
        Assert.Throws<ArgumentException>(() => controls.Add(Button(55)));
        Assert.Throws<ArgumentException>(() => controls.Add(Button(60, float.NaN)));
        Assert.Throws<ArgumentException>(() => controls.Add(Button(float.PositiveInfinity)));
        Assert.Throws<ArgumentException>(() => controls.Add(Button(60) with { Anchor = (TouchAnchor)9 }));
        for (int i = 2; i < 16; i++)
        {
            controls.Add(Button(60));
        }

        Assert.Throws<InvalidOperationException>(() => controls.Add(Button(60)));
        for (int i = 0; i < 32; i++)
        {
            controls.Reserve(0, 0, 1, 1);
        }

        Assert.Throws<InvalidOperationException>(() => controls.Reserve(0, 0, 1, 1));
        controls.Size = 9;
        controls.Opacity = float.NaN;
        Assert.Equal(1.5f, controls.Size);
        Assert.Equal(1f, controls.Opacity);
    }

    [Test]
    public void AFrameAllocatesNothing()
    {
        var r = new Rig();
        r.Frame();
        Play(r);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            Play(r);
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        static void Play(Rig r)
        {
            r.Window.Down(1, 200, 300);
            r.Window.Down(2, 600, 200);
            r.Window.Down(3, JumpX, JumpY);
            r.Frame();
            r.Window.Move(1, 200, 200);
            r.Window.Move(2, 650, 200);
            r.Frame();
            _ = r.Input.AxisValue(r.Ahead, r.Back);
            r.Window.Up(1);
            r.Window.Up(2);
            r.Window.Up(3);
            r.Frame();
            r.Frame();
        }
    }

    /// <summary>
    /// The default layout on a phone, drawn over bright and dark bands. Set RS_TOUCH_PICTURE to a file name to keep the picture.
    /// </summary>
    [Test(Category = "gl")]
    public void TheDefaultLayoutDraws()
    {
        const int width = 2412, height = 1080;
        using var glWindow = Win32GameWindow.Create(new GameWindowOptions { Width = width, Height = height, Hidden = true, VSync = false });
        var phone = new TouchWindow { Width = width, Height = height, Density = 2.55f, SafeArea = new SafeInsets(110, 0, 0, 0) };
        var input = new InputMap();
        input.Attach(phone, true);
        var gl = new GlApi(glWindow.GetProcAddress);
        using var hud = new HudRenderer(gl);
        using var fonts = new Win32FontRasterizer();
        hud.SetFont(fonts);
        hud.Begin(width, height);
        const int band = 268;
        for (int i = 0; i * band < width; i++)
        {
            float shade = i % 2 == 0 ? 0.92f : 0.08f;
            hud.DrawRect(i * band, 0, band, height, shade, shade, i % 2 == 0 ? 1f : shade, 1);
        }

        hud.DrawCrosshair();
        input.Touch.Draw(hud);
        hud.End();

        byte[] pixels = Screenshot.ReadRgba(glWindow);
        if (Environment.GetEnvironmentVariable("RS_TOUCH_PICTURE") is { Length: > 0 } path)
        {
            Screenshot.Write(path, width, height, pixels);
        }

        // The rim of the jump button shows over its band.
        float right = width - (32 * 2.55f), bottom = height - (48 * 2.55f), side = 88 * 2.55f;
        int rimX = (int)(right - (side / 2)), rimY = (int)(bottom - side + 8);
        Assert.True(pixels[((rimY * width) + rimX) * 4] > 150);
    }
}
