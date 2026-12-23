using System;
using System.Collections.Generic;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>Monitors, borderless fullscreen and vsync.</summary>
public sealed unsafe partial class Win32GameWindow : IDisplayWindow
{
    /// <summary>Where the window was before it became borderless.</summary>
    private WINDOWPLACEMENT _placement;

    /// <inheritdoc/>
    public WindowMode Mode { get; private set; }

    /// <inheritdoc/>
    public string DisplayId
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            MONITORINFOEXW monitor = CurrentMonitor();
            return new string(monitor.Device);
        }
    }

    /// <inheritdoc/>
    public bool VSync
    {
        get => _vsync;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _vsync = value;
            ApplySwapInterval();
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var displays = new List<DisplayInfo>();
        var adapter = new DISPLAY_DEVICEW { Size = (uint)sizeof(DISPLAY_DEVICEW) };
        for (uint i = 0; Displays.EnumDisplayDevicesW(null, i, &adapter, 0) != 0; i++)
        {
            if ((adapter.StateFlags & Displays.AttachedToDesktop) == 0 || !TryGetSettings(adapter.DeviceName, out DEVMODEW settings))
            {
                continue;
            }

            string id = new(adapter.DeviceName);
            var monitor = new DISPLAY_DEVICEW { Size = (uint)sizeof(DISPLAY_DEVICEW) };
            bool named = Displays.EnumDisplayDevicesW(adapter.DeviceName, 0, &monitor, 0) != 0 && monitor.DeviceString[0] != 0;
            bool primary = (adapter.StateFlags & Displays.PrimaryDevice) != 0;

            // 0 and 1 stand for the default rate of the hardware.
            int rate = settings.Frequency > 1 ? settings.Frequency : 0;
            displays.Insert(primary ? 0 : displays.Count,
                new DisplayInfo(id, named ? new string(monitor.DeviceString) : id, settings.Width, settings.Height, rate, primary));
        }

        return displays;
    }

    /// <inheritdoc/>
    public void SetMode(WindowMode mode, string? displayId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (mode is not (WindowMode.Windowed or WindowMode.Borderless))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown window mode.");
        }

        RECT target = displayId is null ? CurrentMonitor().Monitor : FindMonitor(displayId);
        if (mode == WindowMode.Borderless)
        {
            if (Mode == WindowMode.Windowed)
            {
                var placement = new WINDOWPLACEMENT { Length = (uint)sizeof(WINDOWPLACEMENT) };
                Displays.GetWindowPlacement(_hwnd, &placement);
                _placement = placement;
                Mode = WindowMode.Borderless; // First, because the calls below send messages that depend on it.
                ChangeStyle(remove: Win32Const.WsOverlappedWindow, add: Win32Const.WsPopup);
            }

            Cover(target);
        }
        else
        {
            if (Mode == WindowMode.Borderless)
            {
                Mode = WindowMode.Windowed;
                ChangeStyle(remove: Win32Const.WsPopup, add: Win32Const.WsOverlappedWindow);
                WINDOWPLACEMENT placement = _placement;
                if (_hidden)
                {
                    placement.ShowCmd = Win32Const.SwHide;
                }

                Displays.SetWindowPlacement(_hwnd, &placement);
                User32.SetWindowPos(_hwnd, 0, 0, 0, 0, 0,
                    Win32Const.SwpNoMove | Win32Const.SwpNoSize | Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate | Win32Const.SwpFrameChanged);
            }

            MoveTo(target);
        }

        if (_hidden)
        {
            FollowWindowSize();
        }

        if (_captured && _focused)
        {
            ApplyCapture(); // A move without a new size also changes where the cursor may go.
        }
    }

    /// <summary>A monitor was added or removed, or has another resolution.</summary>
    private void OnDisplayChange()
    {
        if (Mode == WindowMode.Borderless)
        {
            Cover(CurrentMonitor().Monitor);
        }
    }

    private void Cover(RECT monitor) => User32.SetWindowPos(_hwnd, 0, monitor.Left, monitor.Top, monitor.Right - monitor.Left, monitor.Bottom - monitor.Top,
        Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate | Win32Const.SwpFrameChanged);

    /// <summary>Centres the window on another monitor. Does nothing if it is there already or maximised.</summary>
    private void MoveTo(RECT monitor)
    {
        RECT now = CurrentMonitor().Monitor;
        if ((now.Left == monitor.Left && now.Top == monitor.Top) || Maximized)
        {
            return;
        }

        RECT window;
        Displays.GetWindowRect(_hwnd, &window);
        int x = monitor.Left + (monitor.Right - monitor.Left - (window.Right - window.Left)) / 2;
        int y = monitor.Top + (monitor.Bottom - monitor.Top - (window.Bottom - window.Top)) / 2;
        User32.SetWindowPos(_hwnd, 0, Math.Max(x, monitor.Left), Math.Max(y, monitor.Top), 0, 0,
            Win32Const.SwpNoSize | Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
    }

    private void ChangeStyle(uint remove, uint add)
    {
        nint style = User32.GetWindowLongPtrW(_hwnd, Win32Const.GwlStyle);
        User32.SetWindowLongPtrW(_hwnd, Win32Const.GwlStyle, (nint)(((uint)style & ~remove) | add));
    }

    private MONITORINFOEXW CurrentMonitor()
    {
        var info = new MONITORINFOEXW { Size = (uint)sizeof(MONITORINFOEXW) };
        Displays.GetMonitorInfoW(Displays.MonitorFromWindow(_hwnd, Displays.DefaultToNearest), &info);
        return info;
    }

    private RECT FindMonitor(string id)
    {
        IReadOnlyList<DisplayInfo> displays = GetDisplays();
        string found = "";
        foreach (DisplayInfo display in displays)
        {
            if (display.Id == id || (display.Primary && found.Length == 0))
            {
                found = display.Id;
            }
        }

        fixed (char* name = found)
        {
            return found.Length > 0 && TryGetSettings(name, out DEVMODEW s)
                ? new RECT { Left = s.X, Top = s.Y, Right = s.X + s.Width, Bottom = s.Y + s.Height }
                : CurrentMonitor().Monitor;
        }
    }

    private static bool TryGetSettings(char* device, out DEVMODEW settings)
    {
        var mode = new DEVMODEW { Size = (ushort)sizeof(DEVMODEW) };
        bool found = Displays.EnumDisplaySettingsW(device, Displays.CurrentSettings, &mode) != 0 && mode.Width > 0 && mode.Height > 0;
        settings = mode;
        return found;
    }

    private void ApplySwapInterval()
    {
        // A hidden window has no display to synchronise with; SwapBuffers waits by itself.
        nint swapInterval = _hidden ? 0 : OpenGL32.wglGetProcAddress("wglSwapIntervalEXT");
        if (IsValidProc(swapInterval))
        {
            ((delegate* unmanaged<int, int>)swapInterval)(_vsync ? 1 : 0);
        }
    }
}
