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

/// <summary>
/// What needs a visible or active window. These tests take the focus and move the cursor, so they disturb whoever uses the computer: run the
/// category "window" only when someone asked for it.
/// </summary>
public sealed class ShownWindowTests() : WindowTestBase(hidden: false)
{
    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint extra);

    [Test(Category = "window")]
    public void AWindowIsVisibleUnlessHidden() => Assert.True(IsWindowVisible(_window.Handle));

    [Test(Category = "window")]
    public void MaximizesAndRestores()
    {
        Settle();
        int width = _window.Width;
        _window.Maximized = true;
        Assert.True(_window.Maximized && _window.Width > width);
        _window.Maximized = false;
        Assert.True(!_window.Maximized && _window.Width == width);
    }

    [Test(Category = "window")]
    public void BorderlessRestoresAMaximizedWindow()
    {
        Settle();
        _window.Maximized = true;
        int width = _window.Width, height = _window.Height;
        _window.SetMode(WindowMode.Borderless);
        DisplayInfo display = _window.GetDisplays().First(d => d.Id == _window.DisplayId);
        Assert.Equal((display.Width, display.Height, false), (_window.Width, _window.Height, _window.Maximized));
        _window.SwapBuffers();
        _window.SetMode(WindowMode.Windowed);
        Assert.Equal((width, height, true), (_window.Width, _window.Height, _window.Maximized));
        Assert.True(IsWindowVisible(_window.Handle));
    }

    [Test(Category = "window")]
    public void RelativeModeReportsMotion()
    {
        Settle();
        if (GetForegroundWindow() != _window.Handle)
        {
            // Windows sends raw input only to the foreground window, and may refuse that place to a window opened in the background.
            Console.WriteLine("note: the window is not in the foreground, relative motion was not checked");
            return;
        }

        for (int i = 0; i < 3; i++)
        {
            _window.MouseCaptured = true;
            Assert.Equal(1u, RawDevices());
            Assert.True(MovesRelatively(), $"no relative motion after capture {i + 1}");
            _window.MouseCaptured = false;
            Assert.Equal(0u, RawDevices());
        }
    }

    private bool MovesRelatively()
    {
        _window.PumpEvents();
        mouse_event(1, 7, 0, 0, 0);
        for (int i = 0; i < 50; i++)
        {
            _window.PumpEvents();
            if (_window.MouseDelta.X != 0)
            {
                return true;
            }

            Thread.Sleep(5);
        }

        return false;
    }

    [Test(Category = "window")]
    public void RedrawsInsideTheSizeLoop()
    {
        Settle();
        int calls = 0;
        _window.RedrawRequested = () =>
        {
            calls++;
            Assert.Equal(0, Events().Length);
            Assert.Equal(0.0, _window.WheelDelta);
            Assert.False(_window.WasKeyPressed(Key.J));
            _window.PumpEvents();
            _window.WaitEvents(TimeSpan.FromSeconds(10));
        };
        User32.SetWindowPos(_window.Handle, 0, 50, 50, 500, 400, Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
        Assert.Equal(0, calls, "outside the loop the normal frame draws");

        // The last pump delivered this. A redraw outside a pump must not see it again, the frame that is still running may.
        Send(Win32Const.WmKeyDown, 'K', 0x00250001);
        _window.PumpEvents();

        // The next pump makes these readable; the redraws inside it must not see them, the frame after it must.
        Send(Win32Const.WmMouseWheel, 120u << 16);
        Send(Win32Const.WmKeyDown, 'J', 0x00240001);
        Send(Win32Const.WmEnterSizeMove);
        User32.SetWindowPos(_window.Handle, 0, 50, 50, 600, 450, Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
        Assert.Equal(1, calls);
        Assert.True(_window.WasKeyPressed(Key.K) && Events().Any(e => e.Kind == InputEventKind.KeyDown && e.Key == Key.K));
        Thread.Sleep(40);
        _window.PumpEvents();
        Assert.True(calls >= 2, "the timer did not redraw");
        Assert.Equal(1.0, _window.WheelDelta);
        Assert.True(_window.WasKeyPressed(Key.J));
        _window.PumpEvents();
        Assert.Equal(0.0, _window.WheelDelta);
        Assert.False(_window.WasKeyPressed(Key.J));
        var clock = Stopwatch.StartNew();
        while (calls < 4 && clock.ElapsedMilliseconds < 3000)
        {
            _window.PumpEvents();
            Thread.Sleep(5);
        }

        Assert.True(calls >= 4, "the timer did not redraw");
        _window.RedrawRequested = () => throw new InvalidOperationException("draw failed");
        Assert.Throws<InvalidOperationException>(() =>
        {
            for (int i = 0; i < 300; i++)
            {
                _window.PumpEvents();
                Thread.Sleep(5);
            }
        });

        _window.RedrawRequested = () => calls++;
        Send(Win32Const.WmExitSizeMove);
        Settle();
        int after = calls;
        Settle();
        Assert.Equal(after, calls);
    }
}
