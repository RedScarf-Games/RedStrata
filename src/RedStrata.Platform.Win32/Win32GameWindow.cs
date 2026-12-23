using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>
/// Windows game window: a Win32 window with raw mouse input and an OpenGL context current on the creating thread.
/// Call <see cref="PumpEvents"/> once per frame, then render and <see cref="SwapBuffers"/>.
/// </summary>
public sealed partial class Win32GameWindow : IGameWindow
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _vsync;
    private readonly bool _debug;
    private readonly bool _hidden;
    private readonly GraphicsProfile _profile;
    private string _className = string.Empty;
    private nint _instance;
    private nint _hwnd;
    private nint _hdc;

    /// <summary>What OpenGL draws to: the window, or the pixel buffer of a hidden window.</summary>
    private nint _drawDc;
    private nint _glContext;
    private nint _glModule;
    private nint _gcHandle;
    private bool _classRegistered;
    private bool _disposed;
    private int _width;
    private int _height;
    private bool _closeRequested;
    private bool _focused;

    /// <summary>The focus went away since the last pump ended.</summary>
    private bool _focusLostPending;

    /// <summary>The focus went away during the last pump, even if it is back.</summary>
    private bool _focusLost;
    private bool _captured;

    private Win32GameWindow(GameWindowOptions options)
    {
        _vsync = options.VSync;
        _debug = options.DebugContext;
        _hidden = options.Hidden;
        _profile = options.Profile;
    }

    /// <summary>
    /// Creates the window and its OpenGL context on the calling thread.
    /// Throws <see cref="PlatformNotSupportedException"/> off Windows or when the driver does not have the wanted <see cref="GraphicsProfile"/>.
    /// </summary>
    public static Win32GameWindow Create(GameWindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Win32GameWindow requires Windows.");
        }

        if (options.Width <= 0 || options.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Window size must be positive.");
        }

        // Per-monitor DPI v2; failure (older Windows, or already set) is ignored.
        User32.SetProcessDpiAwarenessContext((nint)(-4));

        var window = new Win32GameWindow(options);
        try
        {
            window.Initialise(options);
        }
        catch
        {
            window.Dispose();
            throw;
        }

        return window;
    }

    /// <inheritdoc/>
    public int Width => _width;

    /// <inheritdoc/>
    public int Height => _height;

    /// <inheritdoc/>
    public bool CloseRequested => _closeRequested;

    /// <summary>
    /// True while the window has keyboard focus. After a pump in which the focus went away and came back it is false until the next pump, so
    /// that a game with a long frame still notices the loss.
    /// </summary>
    public bool Focused => _focused && !_focusLost;

    /// <inheritdoc/>
    public double TimeSeconds => _clock.Elapsed.TotalSeconds;

    /// <inheritdoc/>
    public bool MouseCaptured
    {
        get => _captured;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (value == _captured)
            {
                return;
            }

            _captured = value;
            if (!_focused)
            {
                return;
            }

            if (value)
            {
                ApplyCapture();
            }
            else
            {
                ReleaseCursorClip();

                // A button may still be held; its release must arrive even if the pointer leaves the window now.
                UpdateButtonCapture();
            }
        }
    }

    /// <inheritdoc/>
    public void PumpEvents()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pumping || _redrawing)
        {
            // Called from RedrawRequested: the outer pump is still running.
            return;
        }

        _pumping = true;
        _events.BeginPump();
        try
        {
            ReportSystemState();
            var msg = default(MSG);
            while (!_disposed && _events.HasRoom && User32.PeekMessageW(ref msg, 0, 0, 0, Win32Const.PmRemove) != 0)
            {
                if (msg.Message == Win32Const.WmQuit)
                {
                    _closeRequested = true;
                }

                User32.TranslateMessage(ref msg);
                User32.DispatchMessageW(ref msg);
            }
        }
        finally
        {
            RollInputEdges();
            _events.EndPump();
            _focusLost = _focusLostPending;
            _focusLostPending = false;
            _pumping = false;
        }

        if (!_disposed && _captured && _focused)
        {
            Recentre();
        }

        if (!_disposed && _hidden)
        {
            FollowWindowSize();
        }

        RethrowRedrawFailure();
    }

    /// <inheritdoc/>
    public void SwapBuffers()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Gdi32.SwapBuffers(_drawDc);
        CheckGraphics();
        double frameTime = MaxFrameRate > 0 ? 1.0 / MaxFrameRate : 0;
        if (_hidden && _vsync)
        {
            frameTime = Math.Max(frameTime, HiddenFrameTime);
        }

        if (frameTime > 0)
        {
            WaitForNextFrame(frameTime);
        }
    }

    /// <inheritdoc/>
    public void SetTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        ObjectDisposedException.ThrowIf(_disposed, this);
        User32.SetWindowTextW(_hwnd, title);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_captured && _focused)
        {
            ReleaseCursorClip();
        }

        SetRawMouse(false);
        if (_glContext != 0)
        {
            OpenGL32.wglMakeCurrent(0, 0);
            OpenGL32.wglDeleteContext(_glContext);
            _glContext = 0;
        }

        ReleasePixelBuffer(_pixelBuffer, _drawDc);
        _pixelBuffer = 0;
        _drawDc = 0;

        if (_hdc != 0)
        {
            User32.ReleaseDC(_hwnd, _hdc);
            _hdc = 0;
        }

        if (_hwnd != 0)
        {
            // Detach the handle first so late messages do not reach a disposed instance.
            User32.SetWindowLongPtrW(_hwnd, Win32Const.GwlpUserData, 0);
            User32.DestroyWindow(_hwnd);
            _hwnd = 0;
        }

        if (_gcHandle != 0)
        {
            GCHandle.FromIntPtr(_gcHandle).Free();
            _gcHandle = 0;
        }

        if (_classRegistered)
        {
            User32.UnregisterClassW(_className, _instance);
            _classRegistered = false;
        }

        if (_glModule != 0)
        {
            Kernel32.FreeLibrary(_glModule);
            _glModule = 0;
        }
    }

    private void Initialise(GameWindowOptions options)
    {
        _instance = Kernel32.GetModuleHandleW(null);
        _glModule = Kernel32.LoadLibraryW("opengl32.dll");
        _className = "RedStrata.Win32." + Guid.NewGuid().ToString("N");
        RegisterWindowClass();

        _gcHandle = GCHandle.ToIntPtr(GCHandle.Alloc(this));
        var frame = new RECT { Right = options.Width, Bottom = options.Height };
        User32.AdjustWindowRect(ref frame, Win32Const.WsOverlappedWindow, 0);
        _hwnd = User32.CreateWindowExW(_hidden ? Win32Const.WsExNoActivate : 0, _className, options.Title, Win32Const.WsOverlappedWindow,
            Win32Const.CwUseDefault, Win32Const.CwUseDefault, frame.Right - frame.Left, frame.Bottom - frame.Top,
            0, 0, _instance, _gcHandle);
        if (_hwnd == 0)
        {
            throw Win32Errors.Fail("CreateWindowExW");
        }

        _dpi = User32.GetDpiForWindow(_hwnd);
        _cursor = LoadCursor(CursorShape.Arrow);

        // The monitor, and so the frame thickness, is known only once the window exists.
        POINT outer = Win32Dpi.OuterSize(options.Width, options.Height, _dpi);
        User32.SetWindowPos(_hwnd, 0, 0, 0, outer.X, outer.Y, Win32Const.SwpNoMove | Win32Const.SwpNoZOrder | Win32Const.SwpNoActivate);
        var client = default(RECT);
        User32.GetClientRect(_hwnd, ref client);
        _width = client.Right - client.Left;
        _height = client.Bottom - client.Top;
        CreateGlContext();
        if (!_hidden)
        {
            User32.ShowWindow(_hwnd, Win32Const.SwShow);
        }

        _focusLostPending = false; // Only what happens to the finished window counts.
    }
}
