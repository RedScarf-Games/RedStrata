using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Platform.Win32.Native;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

/// <summary>Drives a real, hidden window with synthetic messages. Slow: needs OpenGL 3.3.</summary>
public sealed class DesktopWindowTests() : WindowTestBase(hidden: true)
{

    [DllImport("user32.dll")]
    private static extern nint GetCapture();

    [DllImport("user32.dll")]
    private static extern nint GetCursor();

    [DllImport("user32.dll")]
    private static extern nint GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern int GetClipCursor(ref RECT rect);

    [Test(Category = "slow")]
    public void DeliversQueuedMessagesInOrder()
    {
        Settle();
        User32.PostMessageW(_window.Handle, Win32Const.WmKeyDown, 'Q', 0x00100001);
        User32.PostMessageW(_window.Handle, Win32Const.WmChar, 0xD83D, 0);
        User32.PostMessageW(_window.Handle, Win32Const.WmChar, 0xDE00, 0);
        User32.PostMessageW(_window.Handle, Win32Const.WmKeyUp, 'Q', unchecked((nint)0xC0100001));
        _window.PumpEvents();
        InputEvent[] e = Events().Where(x => x.Kind is InputEventKind.KeyDown or InputEventKind.KeyUp || x.CodePoint == 0x1F600).ToArray();
        Assert.SequenceEqual([InputEventKind.KeyDown, InputEventKind.Text, InputEventKind.KeyUp], e.Select(x => x.Kind));
        Assert.Equal(Key.Q, e[0].Key);
        _window.PumpEvents();
        Assert.False(Events().Any(x => x.Key == Key.Q));
    }

    [Test(Category = "slow")]
    public void ClientAreaHasTheRequestedSize()
    {
        Assert.Equal(640, _window.Width);
        Assert.Equal(400, _window.Height);
    }

    [Test(Category = "slow")]
    public void TheCursorIsOutsideAfterItLeft()
    {
        Assert.Equal((-1.0, -1.0), _window.MousePosition);
        Send(Win32Const.WmMouseMove, 0, 0x00140005);
        Assert.Equal((5.0, 20.0), _window.MousePosition);
        Send(Win32Const.WmMouseLeave);
        Assert.Equal((-1.0, -1.0), _window.MousePosition);
    }

    [Test(Category = "slow")]
    public void PolledInputDescribesThePumpThatJustRan()
    {
        Settle();
        User32.PostMessageW(_window.Handle, Win32Const.WmKeyDown, 'J', 0x00240001);
        User32.PostMessageW(_window.Handle, Win32Const.WmKeyUp, 'J', unchecked((nint)0xC0240001));
        User32.PostMessageW(_window.Handle, Win32Const.WmRButtonDown, 2, 0x00050005);
        User32.PostMessageW(_window.Handle, Win32Const.WmRButtonUp, 0, 0x00050005);
        User32.PostMessageW(_window.Handle, Win32Const.WmMouseWheel, 240u << 16, 0);
        User32.PostMessageW(_window.Handle, Win32Const.WmChar, 'z', 0);
        _window.PumpEvents();
        var typed = new char[Win32GameWindow.TypedCharsMax];
        Assert.True(_window.WasKeyPressed(Key.J) && !_window.IsKeyDown(Key.J));
        Assert.True(_window.WasMousePressed(MouseButton.Right));
        Assert.Equal(2.0, _window.WheelDelta);
        Assert.True(typed.AsSpan(0, _window.ReadTypedChars(typed)).Contains('z'));
        _window.PumpEvents();
        Assert.False(_window.WasKeyPressed(Key.J) || _window.WasMousePressed(MouseButton.Right));
        Assert.Equal(0.0, _window.WheelDelta);
        Assert.Equal(0, _window.ReadTypedChars(typed));
    }

    [Test(Category = "slow")]
    public void AHiddenWindowNeverAppears()
    {
        var cursor = default(POINT);
        User32.GetCursorPos(ref cursor);
        Settle();
        _window.Maximized = true;
        _window.MouseCaptured = true;
        Send(Win32Const.WmSetFocus);
        _window.PumpEvents();
        _window.SwapBuffers();
        Assert.False(_window.Maximized);
        Assert.False(IsWindowVisible(_window.Handle));
        Assert.True(GetForegroundWindow() != _window.Handle && GetActiveWindow() != _window.Handle);

        // The cursor would be confined to the window and moved to its centre.
        var clip = default(RECT);
        GetClipCursor(ref clip);
        Assert.False(clip.Right - clip.Left == _window.Width && clip.Bottom - clip.Top == _window.Height);
        _window.MouseCaptured = false;
        Send(Win32Const.WmKillFocus);
    }

    [Test(Category = "slow")]
    public unsafe void AHiddenWindowHasPixelsAtEverySize()
    {
        // Larger than most desktops, then another size: the pixels belong to the new one.
        using Win32GameWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata platform test", Width = 4500, Height = 3000, Hidden = true });
        Assert.Equal((4500, 3000), (window.Width, window.Height));
        Check(1, 0);
        POINT outer = Win32Dpi.OuterSize(5000, 400, (uint)Math.Round(window.DpiScale * 96));
        User32.SetWindowPos(window.Handle, 0, 0, 0, outer.X, outer.Y, Win32Const.SwpNoMove | Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
        window.PumpEvents();
        Assert.Equal((5000, 400), (window.Width, window.Height));
        Check(0, 1);
        window.SwapBuffers();
        Check(1, 1);
        Assert.Equal(0u, ((delegate* unmanaged<uint>)window.GetProcAddress("glGetError"))());

        void Check(float red, float green)
        {
            ((delegate* unmanaged<float, float, float, float, void>)window.GetProcAddress("glClearColor"))(red, green, 0, 1);
            ((delegate* unmanaged<uint, void>)window.GetProcAddress("glClear"))(0x4000);
            uint expected = 0xFF000000 | (green > 0 ? 0xFF00u : 0) | (red > 0 ? 0xFFu : 0);
            Assert.Equal(expected, Pixel(0, 0));
            Assert.Equal(expected, Pixel(window.Width - 1, window.Height - 1));
        }

        uint Pixel(int x, int y)
        {
            uint pixel = 0x12345678;
            ((delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)window.GetProcAddress("glReadPixels"))(x, y, 1, 1, 0x1908, 0x1401, &pixel);
            return pixel;
        }
    }

    [Test(Category = "slow")]
    public void AHiddenWindowKeepsThePaceOfADisplay()
    {
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 31; i++)
        {
            _window.SwapBuffers();
        }

        Assert.True(clock.ElapsedMilliseconds >= 450, $"30 frames took {clock.ElapsedMilliseconds} ms");
        using Win32GameWindow free = Win32GameWindow.Create(new GameWindowOptions { Width = 64, Height = 64, VSync = false, Hidden = true });
        clock.Restart();
        for (int i = 0; i < 31; i++)
        {
            free.SwapBuffers();
        }

        Assert.True(clock.ElapsedMilliseconds < 450, $"30 frames without vsync took {clock.ElapsedMilliseconds} ms");
    }

    [Test(Category = "slow")]
    public void RawMouseIsOnlyOnInRelativeMode()
    {
        Assert.Equal(0u, RawDevices());
        for (int i = 0; i < 3; i++)
        {
            _window.MouseCaptured = true;
            Send(Win32Const.WmSetFocus);
            Assert.Equal(1u, RawDevices());
            Send(Win32Const.WmKillFocus);
            Assert.Equal(0u, RawDevices());
            Send(Win32Const.WmSetFocus);
            Assert.Equal(1u, RawDevices());
            _window.MouseCaptured = false;
            Assert.Equal(0u, RawDevices());
        }
    }

    private sealed class Listener(Win32GameWindow window) : IWindowLifecycle
    {
        public string Calls { get; private set; } = "";

        public void Suspending()
        {
            Calls += "suspend ";
            window.PumpEvents(); // Not allowed, but it must not run anything twice.
        }

        public void Resumed() => Calls += "resume ";

        public void MemoryLow(bool critical) => Calls += "memory ";

        public void GraphicsReset() => Calls += "reset ";
    }

    [Test(Category = "slow")]
    public void SleepAndShutdownReachTheGame()
    {
        const nuint status = 10; // The battery changed.
        var game = new Listener(_window);
        User32.PostMessageW(_window.Handle, Win32Const.WmPowerBroadcast, Win32Const.PbtApmResumeAutomatic, 0);
        _window.PumpEvents(); // Nobody listens yet.
        _window.Lifecycle = game;
        foreach (nuint what in new[] { status, Win32Const.PbtApmSuspend, Win32Const.PbtApmSuspend, status, Win32Const.PbtApmResumeAutomatic, Win32Const.PbtApmResumeSuspend })
        {
            User32.PostMessageW(_window.Handle, Win32Const.WmPowerBroadcast, what, 0);
        }

        Assert.Equal("", game.Calls);
        _window.PumpEvents();
        Assert.Equal("suspend resume ", game.Calls);

        // Outside a pump a frame may be running, so the game hears of it later.
        Assert.Equal((nint)1, Send(Win32Const.WmPowerBroadcast, Win32Const.PbtApmSuspend));
        Assert.Equal("suspend resume ", game.Calls);
        _window.PumpEvents();
        Assert.Equal("suspend resume suspend ", game.Calls);
        Send(Win32Const.WmPowerBroadcast, Win32Const.PbtApmResumeAutomatic);
        _window.PumpEvents();
        Assert.Equal("suspend resume suspend resume ", game.Calls);

        // A shutdown that another program stopped, then a real one.
        Assert.Equal((nint)1, Send(0x0011)); // WM_QUERYENDSESSION
        User32.PostMessageW(_window.Handle, Win32Const.WmEndSession, 0, 0);
        _window.PumpEvents();
        Assert.False(_window.CloseRequested);
        User32.PostMessageW(_window.Handle, Win32Const.WmEndSession, 1, 0);
        _window.PumpEvents();
        Assert.True(_window.CloseRequested);
        Assert.Equal("suspend resume suspend resume suspend ", game.Calls);
    }

    [Test(Category = "slow")]
    public void TheFrameRateCanBeLimited()
    {
        Assert.Equal((0, ThermalLevel.None), (_window.MaxFrameRate, _window.Thermal));
        Assert.Throws<ArgumentOutOfRangeException>(() => _window.MaxFrameRate = -1);
        using Win32GameWindow window = Win32GameWindow.Create(new GameWindowOptions { Width = 64, Height = 64, VSync = false, Hidden = true });
        window.MaxFrameRate = 25;

        // The limit holds on average: one frame may come early, at the start or to make up for a late one. So n swaps take at least n - 2
        // frame times of 40 ms, also after a stall, which must not be followed by a burst. The last sleep may end a timer tick early.
        // There is no such promise upwards; 2 s only shows that the waits do not add up to something else.
        for (int run = 0; run < 2; run++)
        {
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 11; i++)
            {
                window.SwapBuffers();
            }

            Assert.InRange(clock.ElapsedMilliseconds, (9 * 40) - 16, 2000);
            Thread.Sleep(200);
        }
    }

    [Test(Category = "slow")]
    public unsafe void ANewContextReplacesTheOldOne()
    {
        foreach (GraphicsProfile profile in Enum.GetValues<GraphicsProfile>())
        {
            Win32GameWindow window;
            try
            {
                window = Win32GameWindow.Create(new GameWindowOptions { Width = 64, Height = 64, Hidden = true, Profile = profile });
            }
            catch (PlatformNotSupportedException e) when (profile == GraphicsProfile.Es30)
            {
                Console.WriteLine("note: " + e.Message);
                return;
            }

            using (window)
            {
                string version = Marshal.PtrToStringUTF8(((delegate* unmanaged<uint, nint>)window.GetProcAddress("glGetString"))(0x1F02))!;
                Assert.Equal(profile == GraphicsProfile.Es30, version.StartsWith("OpenGL ES 3", StringComparison.Ordinal), version);
                uint texture;
                ((delegate* unmanaged<int, uint*, void>)window.GetProcAddress("glGenTextures"))(1, &texture);
                ((delegate* unmanaged<uint, uint, void>)window.GetProcAddress("glBindTexture"))(0x0DE1, texture);
                Assert.True(IsTexture(texture));
                window.SwapBuffers();
                window.RecreateContext();
                Assert.False(IsTexture(texture));
                window.SwapBuffers();
                Assert.Equal(0u, ((delegate* unmanaged<uint>)window.GetProcAddress("glGetError"))());
            }

            bool IsTexture(uint name) => ((delegate* unmanaged<uint, byte>)window.GetProcAddress("glIsTexture"))(name) != 0;
        }
    }

    [Test(Category = "slow")]
    public unsafe void BorderlessCoversTheMonitorAndGoesBack()
    {
        var displays = _window.GetDisplays();
        Assert.True(displays.Count > 0 && displays[0].Primary && displays.Count(d => d.Primary) == 1);
        Assert.Equal(displays.Count, displays.Select(d => d.Id).Distinct().Count());
        string home = _window.DisplayId;
        Assert.True(displays.Any(d => d.Id == home), home);
        foreach (DisplayInfo display in displays)
        {
            Assert.True(display.Width > 0 && display.Height > 0 && display.RefreshRate is 0 or >= 20 && display.Name.Length > 0, display.ToString());
            _window.SetMode(WindowMode.Borderless, display.Id);
            Assert.Equal((WindowMode.Borderless, display.Id, display.Width, display.Height), (_window.Mode, _window.DisplayId, _window.Width, _window.Height));
            uint pixel = 0;
            ((delegate* unmanaged<float, float, float, float, void>)_window.GetProcAddress("glClearColor"))(0, 1, 0, 1);
            ((delegate* unmanaged<uint, void>)_window.GetProcAddress("glClear"))(0x4000);
            ((delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)_window.GetProcAddress("glReadPixels"))(
                display.Width - 1, display.Height - 1, 1, 1, 0x1908, 0x1401, &pixel);
            Assert.Equal(0xFF00FF00, pixel);
        }

        // Another resolution, or a monitor of another scale.
        string last = _window.DisplayId;
        User32.SetWindowPos(_window.Handle, 0, 0, 0, 300, 200, Win32Const.SwpNoMove | Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
        Send(Win32Const.WmDisplayChange, 32);
        Assert.Equal((displays.First(d => d.Id == last).Width, last), (_window.Width, _window.DisplayId));

        _window.SetMode(WindowMode.Borderless, "no such monitor");
        Assert.Equal(displays[0].Id, _window.DisplayId);
        _window.SetMode(WindowMode.Borderless);
        _window.SetMode(WindowMode.Windowed, home);
        Assert.Equal((WindowMode.Windowed, home, 640, 400), (_window.Mode, _window.DisplayId, _window.Width, _window.Height));
        _window.SetMode(WindowMode.Windowed);
        Assert.Equal((640, 400), (_window.Width, _window.Height));
        Assert.False(IsWindowVisible(_window.Handle) || GetForegroundWindow() == _window.Handle);
        Assert.Throws<ArgumentOutOfRangeException>(() => _window.SetMode((WindowMode)2));
    }

    [Test(Category = "slow")]
    public void VSyncCanChange()
    {
        Assert.True(_window.VSync);
        _window.VSync = false;
        Assert.True(Frames() < 450);
        _window.VSync = true;
        Assert.True(Frames() >= 450);

        long Frames()
        {
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 31; i++)
            {
                _window.SwapBuffers();
            }

            return clock.ElapsedMilliseconds;
        }
    }

    [Test(Category = "slow")]
    public void OverflowStaysInTheMessageQueue()
    {
        Settle();
        for (int i = 0; i < 600; i++)
        {
            User32.PostMessageW(_window.Handle, Win32Const.WmChar, (nuint)(0x4E00 + i), 0);
        }

        int next = 0x4E00;
        for (int pump = 0; pump < 5; pump++)
        {
            _window.PumpEvents();
            foreach (InputEvent e in Events().Where(x => x.Kind == InputEventKind.Text))
            {
                Assert.Equal(next++, e.CodePoint);
            }
        }

        Assert.Equal(0x4E00 + 600, next);
    }

    [Test(Category = "slow")]
    public unsafe void FollowsDpiChanges()
    {
        double scale = _window.DpiScale;
        Assert.InRange(scale, 1, 5);
        uint dpi = (uint)Math.Round(scale * 96);
        _window.SetMinimumSize(300, 200);
        uint target = dpi * 3 / 2;
        var suggested = new RECT { Left = 60, Top = 60, Right = 960, Bottom = 660 };
        Send(Win32Const.WmDpiChanged, target | (target << 16), (nint)(&suggested));
        Assert.Near(scale * 1.5, _window.DpiScale, 0.01);
        Assert.InRange(_window.Width, 840, 900);
        Assert.InRange(_window.Height, 520, 600);

        var limits = default(MINMAXINFO);
        Send(Win32Const.WmGetMinMaxInfo, 0, (nint)(&limits));
        POINT expected = Win32Dpi.OuterSize(450, 300, target);
        Assert.Equal(expected.X, limits.MinTrackSize.X);
        Assert.Equal(expected.Y, limits.MinTrackSize.Y);
    }

    [Test(Category = "slow")]
    public void CapturesTheMouseWhileAButtonIsHeld()
    {
        Settle();
        Send(Win32Const.WmLButtonDown, 1, 0x00050005);
        Assert.Equal(_window.Handle, GetCapture());
        Send(Win32Const.WmRButtonDown, 3, 0x00050005);
        Send(Win32Const.WmLButtonUp, 2, 0x00050005);
        Assert.Equal(_window.Handle, GetCapture());
        Send(Win32Const.WmRButtonUp, 0, 0x00050005);
        Assert.Equal((nint)0, GetCapture());

        // Another window takes the capture: the held button ends.
        Send(Win32Const.WmLButtonDown, 1, 0x00050005);
        User32.ReleaseCapture();
        Assert.False(_window.IsMouseDown(MouseButton.Left));
        _window.PumpEvents();
        Assert.Equal(3, Events().Count(x => x.Kind == InputEventKind.MouseUp));
    }

    [Test(Category = "slow")]
    public void ButtonHeldWhenRelativeModeEndsIsCaptured()
    {
        Settle();
        _window.MouseCaptured = true;
        Send(Win32Const.WmSetFocus);
        Send(Win32Const.WmLButtonDown, 1, 0x00050005);
        Assert.Equal((nint)0, GetCapture());
        _window.MouseCaptured = false;
        Assert.Equal(_window.Handle, GetCapture());
        Send(Win32Const.WmLButtonUp, 0, 0x00050005);
        Assert.Equal((nint)0, GetCapture());
        Assert.False(_window.IsMouseDown(MouseButton.Left));
    }

    [Test(Category = "slow")]
    public void AFocusLossWithinOnePumpIsReported()
    {
        Settle();
        Send(Win32Const.WmSetFocus);
        _window.PumpEvents();
        Assert.True(_window.Focused);
        Send(Win32Const.WmKillFocus);
        Assert.False(_window.Focused);
        Send(Win32Const.WmSetFocus);
        _window.PumpEvents();
        Assert.False(_window.Focused);
        _window.PumpEvents();
        Assert.True(_window.Focused);
    }

    [Test(Category = "slow")]
    public void AKeyHeldWhenTheFocusReturnsIsNotPressedAgain()
    {
        Settle();
        Send(Win32Const.WmSetFocus);
        Send(Win32Const.WmKeyDown, 'J', 0x00240001);
        _window.PumpEvents();
        Assert.True(_window.IsKeyDown(Key.J) && _window.WasKeyPressed(Key.J));
        Send(Win32Const.WmKillFocus);
        _window.PumpEvents();
        Assert.False(_window.IsKeyDown(Key.J));
        Send(Win32Const.WmSetFocus);
        Send(Win32Const.WmKeyDown, 'J', 0x40240001);
        _window.PumpEvents();
        Assert.True(_window.IsKeyDown(Key.J));
        Assert.False(_window.WasKeyPressed(Key.J));
        Send(Win32Const.WmKeyUp, 'J', unchecked((nint)0xC0240001));

        // The right Shift key reports "was down" because the left one is.
        Send(Win32Const.WmKeyDown, Win32Const.VkShift, 0x002A0001);
        Send(Win32Const.WmKeyDown, Win32Const.VkShift, 0x40360001);
        _window.PumpEvents();
        Assert.True(_window.WasKeyPressed(Key.LeftShift) && _window.WasKeyPressed(Key.RightShift));
        Send(Win32Const.WmKeyUp, Win32Const.VkShift, unchecked((nint)0xC0360001));
    }

    [Test(Category = "slow")]
    public void LastShiftReleaseEndsBothShiftKeys()
    {
        Settle();
        Send(Win32Const.WmKeyDown, Win32Const.VkShift, 0x002A0001);
        Send(Win32Const.WmKeyDown, Win32Const.VkShift, 0x00360001);
        Assert.True(_window.IsKeyDown(Key.LeftShift) && _window.IsKeyDown(Key.RightShift));
        Send(Win32Const.WmKeyUp, Win32Const.VkShift, unchecked((nint)0xC0360001));
        Assert.False(_window.IsKeyDown(Key.LeftShift) || _window.IsKeyDown(Key.RightShift));
        _window.PumpEvents();
        Assert.SequenceEqual([Key.RightShift, Key.LeftShift], Events().Where(x => x.Kind == InputEventKind.KeyUp).Select(x => x.Key));
    }

    [Test(Category = "slow")]
    public void CursorCloseAndMenuKey()
    {
        Settle();
        _window.SetCursor(CursorShape.Hand);
        Assert.Equal((nint)1, Send(Win32Const.WmSetCursor, (nuint)_window.Handle, Win32Const.HtClient));
        Assert.Equal(User32.LoadCursorW(0, (nint)Win32Const.IdcHand), GetCursor());

        Send(Win32Const.WmClose);
        Assert.True(_window.CloseRequested);
        _window.CancelClose();
        _window.PumpEvents();
        Assert.False(_window.CloseRequested);

        // A tap on Alt must not enter the modal menu loop (this call would not return).
        Send(Win32Const.WmSysCommand, Win32Const.ScKeyMenu, 0);
    }

    [Test(Category = "slow")]
    public void WaitsAndWakes()
    {
        Settle();
        var clock = Stopwatch.StartNew();
        while (true)
        {
            // Real input may end a wait early, so look for one full wait.
            long start = clock.ElapsedMilliseconds;
            _window.WaitEvents(TimeSpan.FromMilliseconds(100));
            if (clock.ElapsedMilliseconds - start >= 80)
            {
                break;
            }

            Assert.True(start < 5000, "never idle");
            _window.PumpEvents();
        }

        for (int i = 0; i < 3; i++)
        {
            var waker = new Thread(() =>
            {
                Thread.Sleep(50);
                _window.Wake();
                _window.Wake();
            });
            waker.Start();
            long start = clock.ElapsedMilliseconds;
            _window.WaitEvents(TimeSpan.FromSeconds(10));
            Assert.InRange(clock.ElapsedMilliseconds - start, 0, 3000);
            waker.Join();
            _window.PumpEvents();
        }

        _window.Dispose();
        _window.Wake();
    }
}
