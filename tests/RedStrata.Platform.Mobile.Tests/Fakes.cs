using System;
using System.Collections.Generic;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Platform.Mobile;
using RedStrata.Testing;

namespace RedStrata.Platform.Mobile.Tests;

internal static class Limits
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Short = TimeSpan.FromMilliseconds(30);
}

/// <summary>Records calls and checks that they come in a legal order on one thread.</summary>
internal sealed class FakeSurface : IMobileSurface
{
    private int _thread;

    public volatile bool Attached;
    public volatile bool LoseContextOnSwap;
    public volatile bool LoseContextOnAttach;
    public volatile bool FailSwap;
    public volatile bool AlwaysFailSwap;
    public volatile bool LoseContextAndFailAttach; // The new context is reported by the next successful attach.
    private bool _lossUnreported;
    public volatile int FailAttaches;
    public int Attaches;
    public int Swaps;
    public int Disposals;
    public int Losses;
    public int LastInterval;
    public nint LastWindow;
    public int Width = 800;
    public int Height = 480;

    public SurfaceState Attach(nint nativeWindow, out int width, out int height)
    {
        Check();
        Assert.False(Attached, "attached twice");
        Assert.True(nativeWindow != 0, "no window");
        width = height = 0;
        if (FailAttaches > 0)
        {
            FailAttaches--;
            return SurfaceState.Failed;
        }

        if (LoseContextAndFailAttach)
        {
            LoseContextAndFailAttach = false;
            _lossUnreported = true;
            Losses++;
            return SurfaceState.Failed;
        }

        Attaches++;
        LastWindow = nativeWindow;
        Attached = true;
        width = Width;
        height = Height;
        if (LoseContextOnAttach)
        {
            LoseContextOnAttach = false;
            Losses++;
            _lossUnreported = true;
        }

        if (_lossUnreported)
        {
            _lossUnreported = false;
            return SurfaceState.ContextLost;
        }

        return SurfaceState.Ready;
    }

    public void Detach()
    {
        Check();
        Assert.True(Attached, "detached without a surface");
        Attached = false;
    }

    public SurfaceState Swap(int interval)
    {
        Check();
        Assert.True(Attached, "swap without a surface");
        Swaps++;
        LastInterval = interval;
        if (LoseContextOnSwap)
        {
            LoseContextOnSwap = false;
            Losses++;
            return SurfaceState.ContextLost;
        }

        if (FailSwap || AlwaysFailSwap)
        {
            FailSwap = false;
            return SurfaceState.Failed;
        }

        return SurfaceState.Ready;
    }

    public nint GetProcAddress(string name) => 42;

    public void Dispose()
    {
        Check();
        Assert.False(Attached, "disposed while attached");
        Disposals++;
    }

    private void Check()
    {
        int current = Environment.CurrentManagedThreadId;
        if (_thread == 0)
        {
            _thread = current;
        }

        Assert.Equal(_thread, current, "surface used on two threads");
        Assert.Equal(0, Disposals, "surface used after dispose");
    }
}

internal sealed class Recorder(FakeSurface surface) : IWindowLifecycle
{
    private readonly object _gate = new();
    private readonly List<string> _calls = new();

    public volatile bool Saved;
    public Action? OnSuspending;

    public string Calls
    {
        get
        {
            lock (_gate)
            {
                return string.Join(",", _calls);
            }
        }
    }

    public int Count(string call)
    {
        lock (_gate)
        {
            return _calls.FindAll(c => c == call).Count;
        }
    }

    public void Suspending()
    {
        Assert.False(Saved, "Suspending twice");
        Assert.False(surface.Attached, "surface still attached while saving");
        OnSuspending?.Invoke();
        Add("suspending");
        Saved = true;
    }

    public void Resumed()
    {
        Assert.True(Saved, "Resumed without Suspending");
        Assert.True(surface.Attached, "Resumed without surface");
        Saved = false;
        Add("resumed");
    }

    public void MemoryLow(bool critical) => Add(critical ? "critical" : "memory");

    public void GraphicsReset()
    {
        Assert.True(surface.Attached, "reset without context");
        Add("reset");
    }

    private void Add(string call)
    {
        lock (_gate)
        {
            _calls.Add(call);
        }
    }
}

/// <summary>A game thread that pumps and swaps like the frame loop until the window is closed.</summary>
internal sealed class Game : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Exception? _error;
    private volatile bool _closing;
    private long _frames;
    private double _time;

    public readonly FakeSurface Surface = new();
    public readonly MobileSession Session;
    public readonly Recorder Recorder;
    public readonly HashSet<int> Down = new();
    public int Began;
    public int Finished;

    /// <summary>Set before the first surface: runs on the game thread each frame.</summary>
    public Action<IGameWindow>? Frame;

    public Game(bool surfaceAvailable = true, Action<Game>? prepare = null)
    {
        Session = new MobileSession(Surface, new RingLogSink(64));
        Recorder = new Recorder(Surface);
        prepare?.Invoke(this);
        _thread = new Thread(Run) { IsBackground = true };
        _thread.Start();
        if (surfaceAvailable)
        {
            Session.SurfaceAvailable(1);
            Assert.True(_ready.Wait(Limits.Wait), "no window");
        }
    }

    public long Frames => Interlocked.Read(ref _frames);

    public double Time => Volatile.Read(ref _time);

    public void WaitReady() => Assert.True(_ready.Wait(Limits.Wait), "no window");

    public void WaitFrames(int count)
    {
        long target = Frames + count;
        Until(() => Frames >= target, "no frames");
    }

    public void Until(Func<bool> condition, string message)
    {
        var spin = new SpinWait();
        long deadline = Environment.TickCount64 + (long)Limits.Wait.TotalMilliseconds;
        while (!condition())
        {
            Assert.True(_thread.IsAlive || condition(), $"game thread ended: {_error}");
            Assert.True(Environment.TickCount64 < deadline, message);
            spin.SpinOnce(sleep1Threshold: -1); // A sleep lasts up to 15 ms on Windows.
        }
    }

    public void Finish()
    {
        _closing = true;
        Session.Close();
        Assert.True(Session.WaitEnded(Limits.Wait), $"the game did not end: {_error}");
        Assert.True(_thread.Join(Limits.Wait), "the game thread hangs");
        if (_error is not null)
        {
            throw new AssertionException($"game thread: {_error}");
        }
    }

    public void Dispose()
    {
        Finish();
        _ready.Dispose();
    }

    private void Run()
    {
        try
        {
            IGameWindow created;
            try
            {
                created = Session.CreateWindow(new GameWindowOptions());
            }
            catch (InvalidOperationException) when (_closing)
            {
                return; // Closed before there was a window.
            }

            using IGameWindow window = created;
            var suspendable = (ISuspendableWindow)window;
            var touch = (ITouchWindow)window;
            suspendable.Lifecycle = Recorder;
            _ready.Set();
            while (!window.CloseRequested)
            {
                window.PumpEvents();
                Volatile.Write(ref _time, window.TimeSeconds);
                foreach (TouchPoint point in touch.Touches)
                {
                    if (point.Phase == TouchPhase.Began)
                    {
                        Assert.True(Down.Add(point.Id), "began twice");
                        Began++;
                    }
                    else if (point.Phase is TouchPhase.Ended or TouchPhase.Cancelled)
                    {
                        Assert.True(Down.Remove(point.Id), "ended without begin");
                        Finished++;
                    }
                    else
                    {
                        Assert.True(Down.Contains(point.Id), "held without begin");
                    }
                }

                Frame?.Invoke(window);
                if (window.Width > 0)
                {
                    window.SwapBuffers();
                }

                Interlocked.Increment(ref _frames);
                Thread.Yield();
            }
        }
        catch (Exception e)
        {
            _error = e;
            Session.NotifyEnded();
        }
    }
}
