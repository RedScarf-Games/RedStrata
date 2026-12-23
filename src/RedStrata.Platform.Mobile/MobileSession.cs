using System;
using System.Threading;
using RedStrata.Core.Diagnostics;

namespace RedStrata.Platform.Mobile;

/// <summary>
/// Connects the UI thread of a mobile system with the game thread. The UI thread posts events; the game thread takes them in
/// <see cref="IGameWindow.PumpEvents"/>, which blocks while the game is suspended or has no surface.
/// </summary>
/// <remarks>
/// The members of this class are thread-safe and their storage is bounded. Only the three Wait and Lost methods block, each with a time limit.
/// The game thread never waits for the UI thread to answer, and nothing outside this class is called while its lock is held.
/// </remarks>
public sealed partial class MobileSession
{
    private const int DefaultRefreshRate = 60;
    private const int MaxRefreshRate = 1000;
    private const float MaxDensity = 16;
    private const float MaxInset = 8192;

    private readonly object _gate = new();
    private readonly IMobileSurface _surface;
    private readonly Logger _log;
    private readonly InputInbox _input = new();

    // All below is guarded by _gate.
    private nint _nativeWindow;
    private long _surfaceVersion;
    private bool _suspendRequested;
    private bool _closeRequested;
    private bool _ended;
    private bool _focused = true;
    private bool _keyboardClosed;
    private float _density = 1;
    private SafeInsets _safeArea;
    private float _keyboardInset;
    private int _refreshRate = DefaultRefreshRate;
    private ThermalLevel _thermal;
    private int _memoryLow; // 0 none, 1 low, 2 critical

    public MobileSession(IMobileSurface surface, ILogSink log)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(log);
        _surface = surface;
        _log = new Logger(log, "Mobile");
    }

    /// <summary>The game wants the soft keyboard shown or hidden. Raised on the game thread.</summary>
    public event Action<bool>? TextInputChanged;

    /// <summary>
    /// A finger changed. At most 10 fingers are followed. Moves of one finger are merged, and a full queue drops moves and new fingers, never
    /// the end of a touch. Ignored while suspended.
    /// </summary>
    public void Touch(in TouchEvent e)
    {
        lock (_gate)
        {
            if (!_suspendRequested)
            {
                _input.Touch(e);
            }
        }
    }

    /// <summary>A key went down or up. Ignored while suspended.</summary>
    public void Key(Key key, bool down)
    {
        lock (_gate)
        {
            if (!_suspendRequested)
            {
                _input.Key(key, down);
            }
        }
    }

    /// <summary>
    /// Typed text. '\b' deletes, '\r' or '\n' is Enter. Other control characters are dropped, as is what exceeds 256 waiting characters.
    /// Ignored while suspended.
    /// </summary>
    public void Text(ReadOnlySpan<char> text)
    {
        lock (_gate)
        {
            if (!_suspendRequested)
            {
                _input.Text(text);
            }
        }
    }

    public void Focus(bool focused)
    {
        lock (_gate)
        {
            _focused = focused;
            if (!focused)
            {
                _input.ReleaseKeys();
            }
        }
    }

    /// <summary>
    /// The player closed the soft keyboard: <see cref="ITouchWindow.TextInputActive"/> becomes false. Ignored while suspended, when the system
    /// hides the keyboard itself: it comes back with its text field.
    /// </summary>
    public void KeyboardClosed()
    {
        lock (_gate)
        {
            _keyboardClosed |= !_suspendRequested;
        }
    }

    /// <summary>Screen measures in surface pixels. Values that make no sense are replaced or keep the earlier one.</summary>
    public void Metrics(float density, SafeInsets safeArea, float keyboardInset, int refreshRate)
    {
        lock (_gate)
        {
            if (density > 0 && density <= MaxDensity)
            {
                _density = density;
            }

            _safeArea = new SafeInsets(Inset(safeArea.Left), Inset(safeArea.Top), Inset(safeArea.Right), Inset(safeArea.Bottom));
            _keyboardInset = Inset(keyboardInset);
            _refreshRate = refreshRate is > 0 and <= MaxRefreshRate ? refreshRate : DefaultRefreshRate;
        }
    }

    public void Thermal(ThermalLevel level)
    {
        lock (_gate)
        {
            _thermal = level <= ThermalLevel.Critical ? level : ThermalLevel.Critical;
        }
    }

    /// <summary>
    /// Reported when the game runs, or before it blocks for a suspension. Dropped while the game is blocked in a suspension: it is not woken
    /// for it, and the warning is stale when it resumes.
    /// </summary>
    public void MemoryLow(bool critical)
    {
        lock (_gate)
        {
            if (!(_suspendRequested && _blockedSuspended))
            {
                _memoryLow = Math.Max(_memoryLow, critical ? 2 : 1);
            }
        }
    }

    /// <summary>
    /// A surface exists, or its size changed. The game thread attaches to it in its next pump. A surface that replaces or resizes an earlier one
    /// is attached again.
    /// </summary>
    public void SurfaceAvailable(nint nativeWindow)
    {
        if (nativeWindow == 0)
        {
            return;
        }

        lock (_gate)
        {
            _nativeWindow = nativeWindow;
            _surfaceVersion++;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>
    /// The surface is about to be destroyed. Returns true once the game thread no longer uses it, false at the time limit (the game thread is
    /// then still busy with it).
    /// </summary>
    public bool SurfaceLost(TimeSpan timeout)
    {
        long deadline = Deadline(timeout);
        lock (_gate)
        {
            _nativeWindow = 0;
            long lost = ++_surfaceVersion;
            Monitor.PulseAll(_gate);
            while (_held && _heldVersion < lost)
            {
                if (!WaitUntil(deadline))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The game leaves the screen. Touches are cancelled and keys released.</summary>
    public void Suspend()
    {
        lock (_gate)
        {
            if (!_suspendRequested)
            {
                _suspendRequested = true;
                _input.ReleaseAll();
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>
    /// Waits for the save after <see cref="Suspend"/>. True when <see cref="IWindowLifecycle.Suspending"/> has returned, or when there is
    /// nothing to save because the game has no window yet or has ended. False at the time limit, or without a suspension.
    /// </summary>
    public bool WaitSuspended(TimeSpan timeout)
    {
        long deadline = Deadline(timeout);
        lock (_gate)
        {
            while (_suspendRequested)
            {
                if (_gameSuspended || _ended || !_windowReady)
                {
                    return true;
                }

                if (!WaitUntil(deadline))
                {
                    break;
                }
            }

            return false;
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            _suspendRequested = false;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Asks the game to end: the pump stops blocking and <see cref="IGameWindow.CloseRequested"/> is true. It cannot be undone.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closeRequested = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>True once the window is disposed or <see cref="NotifyEnded"/> was called.</summary>
    public bool WaitEnded(TimeSpan timeout)
    {
        long deadline = Deadline(timeout);
        lock (_gate)
        {
            while (!_ended)
            {
                if (!WaitUntil(deadline))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static float Inset(float value) => value > 0 ? Math.Min(value, MaxInset) : 0;

    private static long Deadline(TimeSpan timeout) =>
        Environment.TickCount64 + (long)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);

    /// <summary>Waits for a pulse. False if the deadline has passed. The caller holds the lock and checks its condition again.</summary>
    private bool WaitUntil(long deadline)
    {
        long left = deadline - Environment.TickCount64;
        if (left <= 0)
        {
            return false;
        }

        Monitor.Wait(_gate, (int)Math.Min(left, int.MaxValue));
        return true;
    }
}
