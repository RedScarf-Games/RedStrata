using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>Desktop application services: ordered events, DPI, cursor shapes, waiting and redraw during the OS resize loop.</summary>
public sealed partial class Win32GameWindow : IDesktopWindow
{
    /// <summary>Largest client side accepted as a minimum; keeps frame arithmetic far from overflow.</summary>
    private const int MaxMinimumSide = 32767;
    private const nuint RedrawTimerId = 1;
    private const uint RedrawTimerMilliseconds = 15;

    private readonly Win32InputEvents _events = new Win32InputEvents();
    private uint _dpi = Win32Dpi.Default;
    private int _minWidth;
    private int _minHeight;
    private uint _minDpi = Win32Dpi.Default;
    private CursorShape _cursorShape;
    private nint _cursor;
    private bool _buttonCapture;
    private bool _trackingLeave;
    private bool _inSizeMove;
    private bool _pumping;
    private bool _redrawing;
    private ExceptionDispatchInfo? _redrawFailure;
    private int _wakePosted;

    /// <summary>Window handle, 0 after disposal. For tests.</summary>
    internal nint Handle => _hwnd;

    /// <inheritdoc/>
    public int ReadInputEvents(Span<InputEvent> output) => _redrawing ? 0 : _events.Read(output);

    /// <inheritdoc/>
    public double DpiScale => Win32Dpi.ToScale(_dpi);

    /// <inheritdoc/>
    public bool Maximized
    {
        get => _hwnd != 0 && Mode == WindowMode.Windowed && User32.IsZoomed(_hwnd) != 0;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (value != Maximized && Mode == WindowMode.Windowed && !_hidden) // ShowWindow would show it.
            {
                User32.ShowWindow(_hwnd, value ? Win32Const.SwMaximize : Win32Const.SwRestore);
            }
        }
    }

    /// <summary>
    /// Smallest client size, in pixels at the current <see cref="DpiScale"/>, the user can resize the window to (0 = no limit of its own).
    /// It follows later DPI changes. The current size is not changed.
    /// </summary>
    public void SetMinimumSize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        _minWidth = Math.Min(width, MaxMinimumSide);
        _minHeight = Math.Min(height, MaxMinimumSide);
        _minDpi = _dpi;
    }

    /// <inheritdoc/>
    public void SetCursor(CursorShape shape)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (shape == _cursorShape && _cursor != 0)
        {
            return;
        }

        _cursorShape = shape;
        _cursor = LoadCursor(shape);

        // Windows asks for the cursor only when the pointer moves, and never while a button capture is active.
        if (!(_captured && _focused) && (_buttonCapture || IsPointerOverClient()))
        {
            User32.SetCursor(_cursor);
        }
    }

    /// <inheritdoc/>
    public void CancelClose() => _closeRequested = false;

    /// <summary>
    /// Blocks until an event arrives, <see cref="Wake"/> is called or the timeout passes; it may return early.
    /// <see cref="Timeout.InfiniteTimeSpan"/> waits without a limit. Does nothing inside <see cref="RedrawRequested"/>.
    /// </summary>
    public void WaitEvents(TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint milliseconds = ToWaitMilliseconds(timeout);
        if (milliseconds == 0 || _pumping || _redrawing || _events.HasPending)
        {
            return;
        }

        User32.MsgWaitForMultipleObjectsEx(0, 0, milliseconds, Win32Const.QsAllInput, Win32Const.MwmoInputAvailable);
    }

    /// <summary>Ends a pending <see cref="WaitEvents"/>, or the next one. Callable from any thread, also after disposal.</summary>
    public void Wake()
    {
        // At most one wake message is queued, so frequent callers cannot fill the message queue.
        nint hwnd = Volatile.Read(ref _hwnd);
        if (hwnd != 0 && Interlocked.Exchange(ref _wakePosted, 1) == 0
            && User32.PostMessageW(hwnd, Win32Const.WmWake, 0, 0) == 0)
        {
            Volatile.Write(ref _wakePosted, 0);
        }
    }

    /// <summary>
    /// Raised on the window thread while the user drags the window or its frame: on every size change and about 60 times a second. This is
    /// usually inside <see cref="PumpEvents"/>, but also inside a call that resizes the window meanwhile. Draw and swap here.
    /// <see cref="PumpEvents"/> and <see cref="WaitEvents"/> do nothing inside it and <see cref="ReadInputEvents"/> returns 0; pressed edges,
    /// deltas and typed characters read as empty too, so no input is handled twice.
    /// An exception thrown here is rethrown by the <see cref="PumpEvents"/> around it, or the next one.
    /// </summary>
    public Action? RedrawRequested { get; set; }

    /// <summary>Whole milliseconds to wait, rounded up; 0 for "do not wait" and <see cref="uint.MaxValue"/> for "no limit".</summary>
    internal static uint ToWaitMilliseconds(TimeSpan timeout)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return uint.MaxValue;
        }

        return timeout <= TimeSpan.Zero ? 0 : (uint)Math.Min(int.MaxValue, Math.Ceiling(timeout.TotalMilliseconds));
    }

    /// <summary>System cursor resource for a shape.</summary>
    internal static uint CursorResource(CursorShape shape) => shape switch
    {
        CursorShape.Text => Win32Const.IdcIBeam,
        CursorShape.Hand => Win32Const.IdcHand,
        CursorShape.ResizeHorizontal => Win32Const.IdcSizeWe,
        CursorShape.ResizeVertical => Win32Const.IdcSizeNs,
        CursorShape.NotAllowed => Win32Const.IdcNo,
        CursorShape.Wait => Win32Const.IdcWait,
        _ => Win32Const.IdcArrow,
    };

    /// <summary>System cursors are shared by the OS and must not be destroyed.</summary>
    private static nint LoadCursor(CursorShape shape) => User32.LoadCursorW(0, (nint)CursorResource(shape));

    private bool IsPointerOverClient()
    {
        var screen = default(POINT);
        if (User32.GetCursorPos(ref screen) == 0 || User32.WindowFromPoint(screen) != _hwnd)
        {
            return false;
        }

        var client = default(RECT);
        User32.GetClientRect(_hwnd, ref client);
        User32.ScreenToClient(_hwnd, ref screen);
        return screen.X >= 0 && screen.Y >= 0 && screen.X < client.Right && screen.Y < client.Bottom;
    }

    private static KeyModifiers CurrentModifiers() => Win32InputEvents.ToModifiers(
        User32.GetKeyState(Win32Const.VkShift), User32.GetKeyState(Win32Const.VkControl), User32.GetKeyState(Win32Const.VkMenu));

    private void QueueEvent(uint msg, nuint wParam, nint lParam)
    {
        var origin = default(POINT);
        if (msg == Win32Const.WmMouseWheel)
        {
            User32.ClientToScreen(_hwnd, ref origin);
        }

        _events.Translate(msg, wParam, lParam, CurrentModifiers(), origin);
    }

    /// <summary>
    /// Keeps receiving mouse messages outside the window while a button is held, so drags and releases are not lost.
    /// Not used in relative mouse mode, where the pointer is confined to the window anyway.
    /// </summary>
    private void UpdateButtonCapture()
    {
        bool held = _buttonsDown.AsSpan().Contains(true);
        if (held && !_buttonCapture && !_captured)
        {
            _buttonCapture = true;
            User32.SetCapture(_hwnd);
        }
        else if (!held && _buttonCapture)
        {
            // Cleared first: ReleaseCapture sends WM_CAPTURECHANGED before it returns.
            _buttonCapture = false;
            User32.ReleaseCapture();
        }
    }

    /// <summary>Another window took the mouse: the releases will go there, so end the held buttons here.</summary>
    private void OnCaptureChanged(nint newOwner)
    {
        if (!_buttonCapture || newOwner == _hwnd)
        {
            return;
        }

        _buttonCapture = false;
        for (int i = 0; i < ButtonCount; i++)
        {
            if (_buttonsDown[i])
            {
                _buttonsDown[i] = false;
                _events.ReleaseButton((MouseButton)i, CurrentModifiers());
            }
        }
    }

    /// <summary>Asks Windows for one WM_MOUSELEAVE, so hover state can be cleared.</summary>
    private unsafe void TrackMouseLeave()
    {
        if (_trackingLeave || _buttonCapture)
        {
            return;
        }

        var options = new TRACKMOUSEEVENT { Size = (uint)sizeof(TRACKMOUSEEVENT), Flags = Win32Const.TmeLeave, Window = _hwnd };
        _trackingLeave = User32.TrackMouseEvent(ref options) != 0;
    }

    private unsafe void OnDpiChanged(nuint wParam, nint lParam)
    {
        _dpi = Win32Dpi.FromMessage(wParam);
        if (Mode == WindowMode.Borderless)
        {
            return; // It covers its monitor at any scale.
        }

        RECT suggested = *(RECT*)lParam;
        User32.SetWindowPos(_hwnd, 0, suggested.Left, suggested.Top, suggested.Right - suggested.Left, suggested.Bottom - suggested.Top,
            Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
    }

    private unsafe void ApplyMinimumSize(nint lParam)
    {
        POINT outer = Win32Dpi.OuterSize(
            Win32Dpi.Rescale(_minWidth, _minDpi, _dpi), Win32Dpi.Rescale(_minHeight, _minDpi, _dpi), _dpi);
        ref POINT limit = ref ((MINMAXINFO*)lParam)->MinTrackSize;
        if (_minWidth > 0)
        {
            limit.X = Math.Max(limit.X, outer.X);
        }

        if (_minHeight > 0)
        {
            limit.Y = Math.Max(limit.Y, outer.Y);
        }

        if (_hidden)
        {
            // Windows limits a window to the size of the desktop.
            ((MINMAXINFO*)lParam)->MaxTrackSize = new POINT { X = MaxMinimumSide, Y = MaxMinimumSide };
        }
    }

    /// <summary>Windows runs its own message loop while the user drags the frame; a timer keeps the content alive in it.</summary>
    private void OnSizeMove(bool entered)
    {
        _inSizeMove = entered;
        if (!entered)
        {
            User32.KillTimer(_hwnd, RedrawTimerId);
        }
        else if (RedrawRequested is not null)
        {
            User32.SetTimer(_hwnd, RedrawTimerId, RedrawTimerMilliseconds, 0);
        }
    }

    private void RaiseRedraw()
    {
        if (!_inSizeMove || _redrawing || _redrawFailure is not null || RedrawRequested is not { } redraw)
        {
            return;
        }

        _redrawing = true;
        try
        {
            redraw();
        }
        catch (Exception e)
        {
            // An exception must not unwind through the native frames of the window procedure.
            _redrawFailure = ExceptionDispatchInfo.Capture(e);
        }
        finally
        {
            _redrawing = false;
        }
    }

    private void RethrowRedrawFailure()
    {
        if (_redrawFailure is { } failure)
        {
            _redrawFailure = null;
            failure.Throw();
        }
    }
}
