using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform.Mobile;

namespace RedStrata.Platform.Android;

/// <summary>
/// An OpenGL ES 3.0 context through EGL. The context outlives the window surfaces; while no window is attached a 1x1 buffer keeps it current,
/// so that objects can still be changed and deleted. Game thread only.
/// </summary>
internal sealed unsafe class EglSurface : IMobileSurface
{
    private const int MaxConfigs = 64;

    private readonly Logger _log;
    private readonly nint _gles;
    private nint _display;
    private nint _config;
    private nint _context;
    private nint _idle;
    private nint _surface;
    private nint _window;
    private int _maxInterval = 1;
    private long _lastSwap;
    private int _width;
    private int _height;
    private volatile int _refreshRate = 60;
    private int _visual;
    private int _interval = -1;
    private bool _newContext; // Not yet reported to the session.

    public EglSurface(ILogSink log)
    {
        _log = new Logger(log, "Egl");
        NativeLibrary.TryLoad("libGLESv3.so", out _gles);
    }

    /// <summary>Frames per second of the display; set from the UI thread.</summary>
    public int RefreshRate
    {
        set => _refreshRate = Math.Clamp(value, 30, 480);
    }

    /// <summary>Set before the first frame, in a debuggable build that asks for it.</summary>
#if RS_DIAGNOSTICS
    public FrameProbe? Probe { get; set; }

    /// <summary>Called on the game thread when a frame is drawn and not yet presented. For checks that drive a game from outside.</summary>
    public Action? FrameDrawn { get; set; }

    /// <summary>Makes the next <see cref="Swap"/> destroy the context and report it lost, as a driver does.</summary>
    public bool ContextLossRequested { get; set; }
#endif

    public SurfaceState Attach(nint nativeWindow, out int width, out int height)
    {
        width = 0;
        height = 0;
        Detach();
        if (!TryAttach(nativeWindow, out int error))
        {
            if (error != Native.EglContextLost)
            {
                _log.Warn($"Attach failed with EGL error 0x{error:X}.");
                return SurfaceState.Failed;
            }

            DestroyContext();
            if (!TryAttach(nativeWindow, out error))
            {
                _log.Warn($"Attach with a new context failed with EGL error 0x{error:X}.");
                return SurfaceState.Failed;
            }
        }

        int w = 0;
        int h = 0;
        Native.eglQuerySurface(_display, _surface, Native.EglWidth, &w);
        Native.eglQuerySurface(_display, _surface, Native.EglHeight, &h);
        _width = w;
        _height = h;
        width = w;
        height = h;
        _interval = -1;

        // ContextLost also means "new context" the first time; the session only cares when it had one before.
        bool created = _newContext;
        _newContext = false;
        return created ? SurfaceState.ContextLost : SurfaceState.Ready;
    }

    public void Detach()
    {
        if (_surface == 0)
        {
            return;
        }

        Native.eglMakeCurrent(_display, _idle, _idle, _idle == 0 ? 0 : _context);
#if RS_DIAGNOSTICS
        Probe?.Interrupt();
#endif
        Native.eglDestroySurface(_display, _surface);
        _surface = 0;
        ReleaseWindow();
    }

    public SurfaceState Swap(int interval)
    {
        if (_surface == 0)
        {
            return SurfaceState.Failed;
        }

        if (interval != _interval)
        {
            Native.eglSwapInterval(_display, interval);
            _interval = interval;
        }

        if (interval > _maxInterval)
        {
            Pace(interval);
        }

#if RS_DIAGNOSTICS
        FrameDrawn?.Invoke();
        if (ContextLossRequested)
        {
            ContextLossRequested = false;
            _log.Warn("The graphics context is destroyed on request.");
            DestroyContext();
            return SurfaceState.ContextLost;
        }

        Probe?.BeforeSwap(_width, _height);
#endif
        if (Native.eglSwapBuffers(_display, _surface) != 0)
        {
#if RS_DIAGNOSTICS
            Probe?.AfterSwap(interval, _refreshRate);
#endif
            return SurfaceState.Ready;
        }

        int error = Native.eglGetError();
        _log.Warn($"Swap failed with EGL error 0x{error:X}.");
        if (error != Native.EglContextLost)
        {
            return SurfaceState.Failed;
        }

        DestroyContext();
        return SurfaceState.ContextLost;
    }

    public nint GetProcAddress(string name) =>
        _gles != 0 && NativeLibrary.TryGetExport(_gles, name, out nint address) ? address : Native.eglGetProcAddress(name);

    public void Dispose()
    {
        if (_display == 0)
        {
            return;
        }

        Detach();
        DestroyContext();
        Native.eglTerminate(_display);
        Native.eglReleaseThread();
        _display = 0;
    }

    /// <summary>For devices that cap the swap interval: waits so that a frame lasts <paramref name="interval"/> refreshes.</summary>
    private void Pace(int interval)
    {
        int refresh = _refreshRate;

        // Half a refresh early, so that the swap itself meets the intended one.
        long due = _lastSwap + ((2 * interval - 1) * Stopwatch.Frequency / (2 * refresh));
        long wait = (due - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency;
        if (wait > 0)
        {
            Thread.Sleep((int)Math.Min(wait, 100));
        }

        _lastSwap = Stopwatch.GetTimestamp();
    }

    private void ReleaseWindow()
    {
        if (_window != 0)
        {
            Native.ANativeWindow_release(_window);
            _window = 0;
        }
    }

    private bool TryAttach(nint nativeWindow, out int error)
    {
        error = 0;
        if (!EnsureDisplay() || !EnsureContext())
        {
            error = Native.eglGetError();
            return false;
        }

        // An own reference: the view may give up its one while this thread still draws.
        Native.ANativeWindow_acquire(nativeWindow);
        _window = nativeWindow;
        Native.ANativeWindow_setBuffersGeometry(nativeWindow, 0, 0, _visual);
        int none = Native.EglNone;
        _surface = Native.eglCreateWindowSurface(_display, _config, nativeWindow, &none);
        if (_surface == 0 || Native.eglMakeCurrent(_display, _surface, _surface, _context) == 0)
        {
            error = Native.eglGetError();
            Detach();
            ReleaseWindow();
            return false;
        }

        return true;
    }

    private bool EnsureDisplay()
    {
        if (_display != 0)
        {
            return true;
        }

        nint display = Native.eglGetDisplay(0);
        if (display == 0 || Native.eglInitialize(display, null, null) == 0 || !TryChooseConfig(display))
        {
            return false;
        }

        _display = display;
        return true;
    }

    /// <summary>RGB888 with a 24 bit depth buffer and no multisampling; a config without alpha is preferred.</summary>
    private bool TryChooseConfig(nint display)
    {
        int* wanted = stackalloc int[]
        {
            Native.EglRenderableType, Native.EglOpenGlEs3Bit,
            Native.EglSurfaceType, Native.EglWindowBit | Native.EglPbufferBit,
            Native.EglRedSize, 8, Native.EglGreenSize, 8, Native.EglBlueSize, 8, Native.EglDepthSize, 24,
            Native.EglNone,
        };
        nint* configs = stackalloc nint[MaxConfigs];
        int count = 0;
        if (Native.eglChooseConfig(display, wanted, configs, MaxConfigs, &count) == 0 || count <= 0)
        {
            return false;
        }

        int best = -1;
        for (int i = 0; i < count; i++)
        {
            nint config = configs[i];
            if (Value(display, config, Native.EglRedSize) != 8 || Value(display, config, Native.EglGreenSize) != 8
                || Value(display, config, Native.EglBlueSize) != 8 || Value(display, config, Native.EglSamples) != 0)
            {
                continue;
            }

            if (best < 0 || Value(display, config, Native.EglAlphaSize) == 0)
            {
                best = i;
            }

            if (Value(display, config, Native.EglAlphaSize) == 0)
            {
                break;
            }
        }

        _config = configs[Math.Max(best, 0)];
        _visual = Value(display, _config, Native.EglNativeVisualId);
        _maxInterval = Math.Max(1, Value(display, _config, Native.EglMaxSwapInterval));
        return true;
    }

    private static int Value(nint display, nint config, int attribute)
    {
        int value = 0;
        Native.eglGetConfigAttrib(display, config, attribute, &value);
        return value;
    }

    private bool EnsureContext()
    {
        if (_context != 0)
        {
            return true;
        }

        int* context = stackalloc int[] { Native.EglContextClientVersion, 3, Native.EglNone };
        _context = Native.eglCreateContext(_display, _config, 0, context);
        if (_context == 0)
        {
            return false;
        }

        int* size = stackalloc int[] { Native.EglWidth, 1, Native.EglHeight, 1, Native.EglNone };
        _idle = Native.eglCreatePbufferSurface(_display, _config, size);
        _newContext = true;
        return true;
    }

    private void DestroyContext()
    {
        Native.eglMakeCurrent(_display, 0, 0, 0);
        if (_surface != 0)
        {
            Native.eglDestroySurface(_display, _surface);
            _surface = 0;
        }

        ReleaseWindow();
        if (_idle != 0)
        {
            Native.eglDestroySurface(_display, _idle);
            _idle = 0;
        }

        if (_context != 0)
        {
            Native.eglDestroyContext(_display, _context);
            _context = 0;
        }
    }
}
