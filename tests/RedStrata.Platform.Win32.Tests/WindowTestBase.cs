using System;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32.Tests;

/// <summary>One real window per test.</summary>
public abstract class WindowTestBase(bool hidden) : IDisposable
{
    private protected readonly Win32GameWindow _window = Win32GameWindow.Create(
        new GameWindowOptions { Title = "RedStrata platform test", Width = 640, Height = 400, Hidden = hidden });

    public void Dispose() => _window.Dispose();

    protected nint Send(uint msg, nuint wParam = 0, nint lParam = 0) => User32.SendMessageW(_window.Handle, msg, wParam, lParam);

    protected InputEvent[] Events()
    {
        var buffer = new InputEvent[256];
        return buffer[.._window.ReadInputEvents(buffer)];
    }

    /// <summary>Pumps until the messages from creating the window are gone.</summary>
    protected void Settle()
    {
        for (int i = 0; i < 10; i++)
        {
            _window.PumpEvents();
            Thread.Sleep(10);
        }

        _window.PumpEvents();
    }

    protected static unsafe uint RawDevices()
    {
        uint count = 0;
        GetRegisteredRawInputDevices(0, ref count, (uint)sizeof(RAWINPUTDEVICE));
        return count;
    }

    [DllImport("user32.dll")]
    protected static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    protected static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetRegisteredRawInputDevices(nint devices, ref uint count, uint size);
}
