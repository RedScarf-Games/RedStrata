using System;
using System.Diagnostics;
using System.Threading;

namespace RedStrata.Platform.Mobile;

public sealed partial class MobileSession
{
    private const int MaxSurfaceSide = 8192;
    /// <summary>Failures on one surface before the session gives up: about five seconds.</summary>
    private const int MaxFailures = 20;

    /// <summary>Time between two attempts on a surface that failed. Tests shorten it.</summary>
    internal int RetryMilliseconds { get; set; } = 250;

    // Guarded by _gate, written by the game thread.
    private bool _windowReady;
    private bool _gameSuspended;
    private bool _blockedSuspended; // The game thread waits for the end of a suspension.
    private bool _held; // The game thread uses the native window of _heldVersion.
    private long _heldVersion;

    // Game thread only.
    private bool _created;
    private bool _released;
    private bool _pumping;
    private bool _hasContext;
    private bool _resetPending;
    private long _failedVersion; // The surface the two counts and _retryAt belong to.
    private int _failures; // Failed attaches and swaps since the last presented frame.
    private int _swapFailures; // Failed swaps in a row.
    private long _retryAt;
    private MobileGameWindow? _window;

    private enum Step
    {
        Done,
        Detach,
        Suspend,
        Attach,
        Reset,
        Resume,
        MemoryLow,
        GiveUp,
    }

    /// <summary>
    /// Waits for a surface, creates the context and returns the window, which implements <see cref="ITouchWindow"/> and
    /// <see cref="ISuspendableWindow"/>. Game thread, once per session. Throws if the session is closed first or no context can be made.
    /// </summary>
    public IGameWindow CreateWindow(GameWindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_created || _released)
        {
            throw new InvalidOperationException("A mobile session has one window.");
        }

        _created = true;
        bool ready = false;
        try
        {
            var window = new MobileGameWindow(this, options.VSync);
            AttachFirst(window);
            _failures = 0;
            _resetPending = false; // Nothing has been loaded into an earlier context.
            _window = window;
            lock (_gate)
            {
                _windowReady = true;
                ReadState(window);
            }

            ready = true;
            return window;
        }
        finally
        {
            if (!ready)
            {
                NotifyEnded();
            }
        }
    }

    /// <summary>
    /// Releases the surface and lets <see cref="WaitEnded"/> return. Game thread. Disposing the window does it too; call it when the game
    /// thread ends without a window. Further calls do nothing.
    /// </summary>
    public void NotifyEnded()
    {
        if (_released)
        {
            return;
        }

        _released = true;
        try
        {
            try
            {
                if (_window is { TextInputActive: true } window)
                {
                    window.TextInputActive = false;
                }
            }
            catch (Exception e)
            {
                _log.Error("The keyboard could not be closed.", e); // The surface is released all the same.
            }

            if (_held)
            {
                Detach();
            }

            _surface.Dispose();
        }
        finally
        {
            lock (_gate)
            {
                _ended = true;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>
    /// The game no longer listens, so it is finishing and may not pump again: the surface is released now, or <see cref="SurfaceLost"/> would
    /// wait for its time limit. The context stays usable. A later pump attaches again.
    /// </summary>
    internal void LifecycleRemoved()
    {
        if (!_released && _held)
        {
            Detach();
        }
    }

    internal nint GetProcAddress(string name) => _surface.GetProcAddress(name);

    internal void RaiseTextInputChanged(bool active) => TextInputChanged?.Invoke(active);

    internal void Pump(MobileGameWindow window)
    {
        if (_released)
        {
            return;
        }

        if (_pumping)
        {
            throw new InvalidOperationException("PumpEvents must not be called from a lifecycle callback.");
        }

        _pumping = true;
        try
        {
            bool memoryReported = false;
            while (true)
            {
                Step step = NextStep(window, memoryReported, out int memoryLow);
                switch (step)
                {
                    case Step.Detach:
                        Detach();
                        break;
                    case Step.Suspend:
                        Suspending(window);
                        break;
                    case Step.Attach:
                        Attach(window);
                        break;
                    case Step.Reset:
                        _resetPending = false;
                        window.Lifecycle?.GraphicsReset();
                        break;
                    case Step.Resume:
                        window.StartClock();
                        window.Lifecycle?.Resumed();
                        if (window.TextInputActive)
                        {
                            RaiseTextInputChanged(true); // The system hid the keyboard.
                        }

                        break;
                    case Step.MemoryLow:
                        memoryReported = true;
                        window.Lifecycle?.MemoryLow(memoryLow == 2);
                        break;
                    case Step.GiveUp:
                        _log.Error("The surface stays unusable.");
                        throw new GraphicsLostException("The graphics surface cannot be used.");
                    default:
                        window.StartClock();
                        lock (_gate)
                        {
                            ReadState(window);
                            window.Read(_input);
                        }

                        return;
                }
            }
        }
        finally
        {
            _pumping = false;
        }
    }

    internal void Swap(MobileGameWindow window)
    {
        if (_released || !_held)
        {
            return;
        }

        int refreshRate;
        lock (_gate)
        {
            refreshRate = _refreshRate;
        }

        SurfaceState state = _surface.Swap(SwapInterval(refreshRate, window.MaxFrameRate, window.VSync));
        if (state == SurfaceState.Ready)
        {
            _failures = 0;
            _swapFailures = 0;
            return;
        }

        if (state == SurfaceState.ContextLost)
        {
            _resetPending = true;
            _log.Warn("The graphics context was lost.");
        }
        else
        {
            CountFailure("The surface could not be presented.");
            if (++_swapFailures >= 2)
            {
                _retryAt = Environment.TickCount64 + RetryMilliseconds;
            }
        }

        window.SetSize(0, 0);
        Detach();
    }

    /// <summary>Refreshes per frame that keep the rate at or below the limit. A display that reports 1 Hz too much is allowed for.</summary>
    private static int SwapInterval(int refreshRate, int maxFrameRate, bool vsync)
    {
        if (maxFrameRate <= 0)
        {
            return vsync ? 1 : 0;
        }

        return (int)Math.Max((refreshRate - 1L + maxFrameRate - 1) / maxFrameRate, 1);
    }

    /// <summary>Decides what the pump does next, and blocks while there is nothing to do but the game may not go on.</summary>
    private Step NextStep(MobileGameWindow window, bool memoryReported, out int memoryLow)
    {
        memoryLow = 0;
        lock (_gate)
        {
            while (true)
            {
                if (_suspendRequested && !_gameSuspended)
                {
                    return _held ? Step.Detach : Step.Suspend;
                }

                if (_held && (_suspendRequested || _heldVersion != _surfaceVersion))
                {
                    return Step.Detach;
                }

                // While suspended only before the first wait: a game in the background is not woken for it.
                if (_memoryLow != 0 && !memoryReported && (_suspendRequested ? !_blockedSuspended : _held && !_gameSuspended))
                {
                    memoryLow = _memoryLow;
                    _memoryLow = 0;
                    return Step.MemoryLow;
                }

                if (_closeRequested)
                {
                    return Step.Done;
                }

                if (_suspendRequested)
                {
                    _blockedSuspended = true;
                    _memoryLow = 0;
                    Block(window, Timeout.Infinite);
                    continue;
                }

                if (!_held)
                {
                    if (_nativeWindow == 0)
                    {
                        Block(window, Timeout.Infinite);
                        continue;
                    }

                    if (_failedVersion == _surfaceVersion && _failures >= MaxFailures)
                    {
                        return Step.GiveUp;
                    }

                    long wait = _failedVersion == _surfaceVersion ? _retryAt - Environment.TickCount64 : 0;
                    if (wait > 0)
                    {
                        Block(window, (int)wait);
                        continue;
                    }

                    return Step.Attach;
                }

                // Kept until there is someone to restore the objects.
                if (_resetPending && window.Lifecycle is not null)
                {
                    return Step.Reset;
                }

                if (_gameSuspended)
                {
                    _gameSuspended = false;
                    _blockedSuspended = false;
                    ConsumeKeyboardClosed(window); // Before the keyboard is asked for again.
                    return Step.Resume;
                }

                return Step.Done;
            }
        }
    }

    private void Block(MobileGameWindow window, int milliseconds)
    {
        window.StopClock();
        Monitor.Wait(_gate, milliseconds);
    }

    private void Suspending(MobileGameWindow window)
    {
        window.StopClock();
        try
        {
            window.Lifecycle?.Suspending();
        }
        catch (Exception e)
        {
            _log.Error("The save before the suspension failed.", e); // The UI thread must not wait for it any longer.
        }

        lock (_gate)
        {
            _gameSuspended = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Attaches to the newest surface, if there is still one.</summary>
    private SurfaceState Attach(MobileGameWindow window)
    {
        nint nativeWindow;
        lock (_gate)
        {
            nativeWindow = _nativeWindow;
            if (nativeWindow == 0)
            {
                return SurfaceState.Failed;
            }

            _held = true;
            _heldVersion = _surfaceVersion;
        }

        SurfaceState state = SurfaceState.Failed;
        int width = 0;
        int height = 0;
        try
        {
            state = _surface.Attach(nativeWindow, out width, out height);
        }
        finally
        {
            if (state == SurfaceState.Failed)
            {
                CountFailure("The surface could not be attached.");
                _retryAt = Environment.TickCount64 + RetryMilliseconds;
                lock (_gate)
                {
                    _held = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }

        if (state == SurfaceState.Failed)
        {
            return state;
        }

        _resetPending |= state == SurfaceState.ContextLost && _hasContext;
        _hasContext = true;
        window.SetSize(Math.Clamp(width, 0, MaxSurfaceSide), Math.Clamp(height, 0, MaxSurfaceSide));
        return state;
    }

    /// <summary>Counts a failure of the held surface. Only the first of a series is logged.</summary>
    private void CountFailure(string message)
    {
        if (_failedVersion != _heldVersion)
        {
            _failedVersion = _heldVersion;
            _failures = 0;
            _swapFailures = 0;
            _retryAt = 0;
        }

        if (_failures++ == 0)
        {
            _log.Warn(message);
        }
    }

    private void Detach()
    {
        _window?.SetSize(0, 0);
        try
        {
            _surface.Detach();
        }
        finally
        {
            lock (_gate)
            {
                _held = false;
                Monitor.PulseAll(_gate);
            }
        }
    }

    private void AttachFirst(MobileGameWindow window)
    {
        int failures = 0;
        while (true)
        {
            lock (_gate)
            {
                while (!_closeRequested && _nativeWindow == 0)
                {
                    Monitor.Wait(_gate);
                }

                if (_closeRequested)
                {
                    throw new InvalidOperationException("The session was closed before a window could be created.");
                }

                if (_failedVersion == _surfaceVersion && _retryAt > Environment.TickCount64)
                {
                    Monitor.Wait(_gate, RetryMilliseconds);
                    continue;
                }
            }

            if (Attach(window) == SurfaceState.Failed)
            {
                if (++failures >= MaxFailures)
                {
                    throw new InvalidOperationException("No graphics context could be created.");
                }

                continue;
            }

            lock (_gate)
            {
                if (_heldVersion == _surfaceVersion)
                {
                    return;
                }
            }

            Detach(); // The surface changed meanwhile.
        }
    }

    /// <summary>The caller holds the lock.</summary>
    private void ConsumeKeyboardClosed(MobileGameWindow window)
    {
        if (_keyboardClosed)
        {
            _keyboardClosed = false;
            window.ForgetTextInput();
        }
    }

    /// <summary>Copies the state of the screen into the window. Input is taken only by the pump. The caller holds the lock.</summary>
    private void ReadState(MobileGameWindow window)
    {
        Debug.Assert(Monitor.IsEntered(_gate));
        window.CloseRequested = _closeRequested;
        window.Focused = _focused && !_suspendRequested;
        window.Density = _density;
        window.SafeArea = _safeArea;
        window.KeyboardInset = _keyboardInset;
        window.Thermal = _thermal;
        ConsumeKeyboardClosed(window);

        if (window.Lifecycle is null)
        {
            _memoryLow = 0;
        }
    }
}
