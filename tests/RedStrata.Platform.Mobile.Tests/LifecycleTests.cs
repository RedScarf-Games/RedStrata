using System;
using System.Collections.Generic;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Platform.Mobile;
using RedStrata.Testing;

namespace RedStrata.Platform.Mobile.Tests;

public sealed class LifecycleTests
{
    [Test]
    public void SaveIsDoneWhenWaitSuspendedReturns()
    {
        using var game = new Game(prepare: g => g.Recorder.OnSuspending = () => Thread.Sleep(50));
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        Assert.True(game.Recorder.Saved);
        Assert.False(game.Surface.Attached);
        long frames = game.Frames;
        Thread.Sleep(20);
        Assert.Equal(frames, game.Frames, "the pump must block");

        game.Session.Resume();
        game.WaitFrames(2);
        Assert.True(game.Surface.Attached);
        Assert.Equal("suspending,resumed", game.Recorder.Calls);
    }

    [Test]
    public void TimeStandsStillWhileSuspended()
    {
        using var game = new Game();
        game.WaitFrames(2);
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        double before = game.Time;
        Thread.Sleep(300);
        game.Session.Resume();
        game.WaitFrames(1);
        Assert.InRange(game.Time - before, 0, 0.2);
    }

    [Test]
    public void ResumeWaitsForTheSurface()
    {
        using var game = new Game();
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        Assert.True(game.Session.SurfaceLost(Limits.Wait));
        game.Session.Resume();
        Thread.Sleep(20);
        Assert.Equal("suspending", game.Recorder.Calls);
        game.Session.SurfaceAvailable(2);
        game.Until(() => game.Recorder.Count("resumed") == 1, "not resumed");
        Assert.Equal((nint)2, game.Surface.LastWindow);
    }

    [Test]
    public void SurfaceLostAndReplacedWhileRunning()
    {
        using var game = new Game();
        for (int i = 0; i < 20; i++)
        {
            Assert.True(game.Session.SurfaceLost(Limits.Wait));
            Assert.False(game.Surface.Attached);
            game.Session.SurfaceAvailable(2 + i);
        }

        game.WaitFrames(2);
        Assert.True(game.Surface.Attached);
        Assert.Equal("", game.Recorder.Calls);
    }

    [Test]
    public void SizeChangeAttachesAgain()
    {
        using var game = new Game();
        int width = 0;
        game.Frame = window => Volatile.Write(ref width, window.Width);
        game.Surface.Width = 1024;
        game.Session.SurfaceAvailable(1);
        game.Until(() => Volatile.Read(ref width) == 1024, "old size");
    }

    [Test]
    public void CloseWhileSuspendedEndsWithoutResume()
    {
        var game = new Game();
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        game.Finish();
        Assert.Equal("suspending", game.Recorder.Calls);
        Assert.Equal(1, game.Surface.Disposals);
        Assert.True(game.Session.WaitSuspended(TimeSpan.Zero), "ended");
    }

    [Test]
    public void SuspendAndCloseTogetherStillSaves()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var game = new Game();
        game.Frame = _ =>
        {
            entered.Set();
            release.Wait(Limits.Wait);
        };
        Assert.True(entered.Wait(Limits.Wait));
        game.Session.Suspend();
        game.Session.Close();
        release.Set();
        game.Finish();
        Assert.Equal("suspending", game.Recorder.Calls);
    }

    [Test]
    public void TimeoutsReturnWhileTheGameIsBusy()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var game = new Game();
        game.Frame = _ =>
        {
            entered.Set();
            release.Wait(Limits.Wait);
        };
        Assert.True(entered.Wait(Limits.Wait));
        Assert.False(game.Session.WaitSuspended(Limits.Short), "not suspended");
        game.Session.Suspend();
        Assert.False(game.Session.WaitSuspended(Limits.Short));
        Assert.False(game.Session.SurfaceLost(Limits.Short));
        Assert.False(game.Session.WaitEnded(Limits.Short));
        release.Set();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
    }

    [Test]
    public void NothingToSaveBeforeTheWindow()
    {
        var game = new Game(surfaceAvailable: false);
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        Assert.True(game.Session.SurfaceLost(Limits.Wait));
        game.Session.SurfaceAvailable(3);
        game.WaitReady();
        game.Until(() => game.Recorder.Saved, "the first pump must suspend");
        game.Finish();
    }

    [Test]
    public void CloseBeforeASurfaceFailsTheWindow()
    {
        var surface = new FakeSurface();
        var session = new MobileSession(surface, new RingLogSink(8));
        session.Close();
        Assert.Throws<InvalidOperationException>(() => session.CreateWindow(new GameWindowOptions()));
        Assert.True(session.WaitEnded(TimeSpan.Zero));
        Assert.Equal(1, surface.Disposals);
        session.NotifyEnded();
        Assert.Equal(1, surface.Disposals);
        Assert.Throws<InvalidOperationException>(() => session.CreateWindow(new GameWindowOptions()));
    }

    [Test]
    public void ContextLossGivesOneResetBeforeResumed()
    {
        using var game = new Game();
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        game.Surface.LoseContextOnAttach = true;
        game.Session.Resume();
        game.Until(() => game.Recorder.Count("resumed") == 1, "not resumed");
        game.WaitFrames(3);
        Assert.Equal("suspending,reset,resumed", game.Recorder.Calls);
    }

    [Test]
    public void ContextLossAtSwapGivesOneReset()
    {
        using var game = new Game();
        game.Surface.LoseContextOnSwap = true;
        game.Until(() => game.Recorder.Count("reset") == 1, "no reset");
        game.Surface.LoseContextOnSwap = true;
        game.Until(() => game.Recorder.Count("reset") == 2, "no second reset");
        game.WaitFrames(3);
        Assert.Equal("reset,reset", game.Recorder.Calls);
    }

    [Test]
    public void LossAtSwapAndAtAttachIsOneReset()
    {
        using var game = new Game();
        game.Frame = _ =>
        {
            if (game.Surface.Losses == 0)
            {
                game.Surface.LoseContextOnSwap = true;
                game.Surface.LoseContextOnAttach = true;
            }
        };
        game.Until(() => game.Surface.Losses == 2, "not lost");
        game.WaitFrames(3);
        Assert.Equal("reset", game.Recorder.Calls);
    }

    [Test]
    public void FailedSwapAndAttachRecover()
    {
        using var game = new Game();
        game.Surface.FailAttaches = 1;
        game.Surface.FailSwap = true;
        game.Until(() => game.Surface.Attaches == 2, "not attached again");
        game.WaitFrames(2);
        Assert.Equal("", game.Recorder.Calls);
    }

    [Test]
    public void MemoryLowWhenRunningAndBeforeBlocking()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var game = new Game();
        game.Session.MemoryLow(false);
        game.Until(() => game.Recorder.Count("memory") == 1, "not reported");
        game.Frame = _ =>
        {
            entered.Set();
            release.Wait(Limits.Wait);
        };
        Assert.True(entered.Wait(Limits.Wait));
        game.Session.MemoryLow(false);
        game.Session.MemoryLow(true);
        game.Session.Suspend();
        release.Set();
        game.Until(() => game.Recorder.Count("critical") == 1, "not reported before blocking");
        Thread.Sleep(10);
        game.Session.MemoryLow(false); // Dropped: the game is blocked.
        Thread.Sleep(20);
        Assert.Equal("memory,suspending,critical", game.Recorder.Calls);
        game.Session.Resume();
        game.Until(() => game.Recorder.Count("resumed") == 1, "not resumed");
        game.WaitFrames(3);
        Assert.Equal("memory,suspending,critical,resumed", game.Recorder.Calls);
        game.Session.MemoryLow(false);
        game.Until(() => game.Recorder.Count("memory") == 2, "not reported after resume");
    }

    [Test]
    public void KeyboardClosedBySuspensionComesBackWithItsField()
    {
        var asked = new List<bool>();
        using var game = new Game();
        game.Session.TextInputChanged += asked.Add;
        bool shown = false;
        bool active = false;
        game.Frame = window =>
        {
            var touch = (ITouchWindow)window;
            if (!shown)
            {
                touch.TextInputActive = shown = true;
            }

            active = touch.TextInputActive;
        };
        game.WaitFrames(2);
        game.Session.Suspend();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        game.Session.KeyboardClosed();
        game.Session.Resume();
        game.Until(() => game.Recorder.Count("resumed") == 1, "not resumed");
        game.WaitFrames(3);
        Assert.True(Volatile.Read(ref active), "the field lost its keyboard");
        Assert.SequenceEqual(new[] { true, true }, asked);
    }

    [Test]
    public void KeyboardClosedBeforeSuspensionStaysClosed()
    {
        var asked = new List<bool>();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var game = new Game();
        game.Session.TextInputChanged += asked.Add;
        bool active = true;
        bool shown = false;
        game.Frame = window =>
        {
            var touch = (ITouchWindow)window;
            if (!shown)
            {
                touch.TextInputActive = shown = true;
                entered.Set();
                release.Wait(Limits.Wait);
            }

            active = touch.TextInputActive;
        };
        Assert.True(entered.Wait(Limits.Wait));
        game.Session.KeyboardClosed();
        game.Session.Suspend();
        release.Set();
        Assert.True(game.Session.WaitSuspended(Limits.Wait));
        game.Session.Resume();
        game.Until(() => game.Recorder.Count("resumed") == 1, "not resumed");
        game.WaitFrames(3);
        Assert.False(Volatile.Read(ref active));
        Assert.SequenceEqual(new[] { true }, asked);
    }

    [Test]
    public void ContextMadeByAFailedAttachIsStillReset()
    {
        using var game = new Game(prepare: g => g.Session.RetryMilliseconds = 1);
        game.Surface.LoseContextAndFailAttach = true;
        game.Session.SurfaceAvailable(2);
        game.Until(() => game.Recorder.Count("reset") == 1, "no reset");
    }

    [Test]
    public void SurfaceThatStaysUnusableEndsThePump()
    {
        var surface = new FakeSurface();
        var log = new RingLogSink(64);
        var session = new MobileSession(surface, log) { RetryMilliseconds = 1 };
        session.SurfaceAvailable(1);
        using IGameWindow window = session.CreateWindow(new GameWindowOptions());
        surface.FailAttaches = int.MaxValue;
        session.SurfaceAvailable(2);
        Assert.Throws<GraphicsLostException>(window.PumpEvents);
        Assert.Equal(int.MaxValue - 20, surface.FailAttaches);
        Assert.Equal(2, log.Tail(64).Length);
        Assert.Throws<GraphicsLostException>(window.PumpEvents);

        surface.FailAttaches = 0;
        session.SurfaceAvailable(3);
        window.PumpEvents();
        Assert.True(surface.Attached);
    }

    [Test]
    public void SwapThatAlwaysFailsIsSlowedDownAndGivenUp()
    {
        var surface = new FakeSurface();
        var session = new MobileSession(surface, new RingLogSink(64)) { RetryMilliseconds = 5 };
        session.SurfaceAvailable(1);
        using IGameWindow window = session.CreateWindow(new GameWindowOptions());
        surface.AlwaysFailSwap = true;
        long start = Environment.TickCount64;
        Assert.Throws<GraphicsLostException>(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                window.PumpEvents();
                window.SwapBuffers();
            }
        });
        Assert.Equal(20, surface.Swaps);
        Assert.True(Environment.TickCount64 - start >= 18 * 4, "no delay between attempts");
    }

    [Test]
    public void RemovingTheLifecycleReleasesTheSurface()
    {
        var surface = new FakeSurface();
        var session = new MobileSession(surface, new RingLogSink(8));
        session.SurfaceAvailable(1);
        using IGameWindow window = session.CreateWindow(new GameWindowOptions());
        var suspendable = (ISuspendableWindow)window;
        suspendable.Lifecycle = new Recorder(surface);
        suspendable.Lifecycle = null;
        Assert.False(surface.Attached);
        Assert.Equal(0, window.Width);
        Assert.True(session.SurfaceLost(TimeSpan.Zero));
        Assert.Equal((nint)42, window.GetProcAddress("glDeleteBuffers"));
    }

    [Test]
    public void ThrowingKeyboardHandlerStillReleasesTheSurface()
    {
        var surface = new FakeSurface();
        var session = new MobileSession(surface, new RingLogSink(8));
        session.TextInputChanged += active =>
        {
            if (!active)
            {
                throw new InvalidOperationException("view is gone");
            }
        };
        session.SurfaceAvailable(1);
        var window = (ITouchWindow)session.CreateWindow(new GameWindowOptions());
        window.TextInputActive = true;
        window.Dispose();
        Assert.False(surface.Attached);
        Assert.Equal(1, surface.Disposals);
        Assert.True(session.WaitEnded(TimeSpan.Zero));
    }

    [Test]
    public void ThrowingSaveDoesNotBlockTheUiThread()
    {
        var surface = new FakeSurface();
        var log = new RingLogSink(8);
        var session = new MobileSession(surface, log);
        session.SurfaceAvailable(1);
        using IGameWindow window = session.CreateWindow(new GameWindowOptions());
        ((ISuspendableWindow)window).Lifecycle = new Throwing();
        session.Suspend();
        session.Close();
        window.PumpEvents();
        Assert.True(session.WaitSuspended(TimeSpan.Zero));
        Assert.True(string.Join('\n', log.Tail(8)).Contains("save"));
    }

    [Test]
    public void RandomEventOrdersNeverHang()
    {
        ulong state = 0x5EED;
        for (int run = 0; run < 1000; run++)
        {
            var trace = new List<int>();
            try
            {
                RandomRun(ref state, trace);
            }
            catch (AssertionException e)
            {
                throw new AssertionException($"run {run}, steps {string.Join(' ', trace)}: {e.Message}");
            }
        }
    }

    private static void RandomRun(ref ulong state, List<int> trace)
    {
        var game = new Game(surfaceAvailable: false);
        MobileSession session = game.Session;
        bool suspended = false;
        int steps = 4 + (int)(Hash64.Next(ref state) % 24);
        for (int i = 0; i < steps; i++)
        {
            int action = (int)(Hash64.Next(ref state) % 16);
            int finger = (int)(Hash64.Next(ref state) % 3);
            trace.Add(action);
            switch (action)
            {
                case 0:
                    session.Suspend();
                    suspended = true;
                    break;
                case 1:
                    session.Resume();
                    suspended = false;
                    break;
                case 2:
                    session.SurfaceAvailable(1 + finger);
                    break;
                case 3:
                    Assert.True(session.SurfaceLost(Limits.Wait), "surface still in use");
                    break;
                case 4:
                    Assert.Equal(suspended, session.WaitSuspended(suspended ? Limits.Wait : TimeSpan.Zero));
                    break;
                case 5:
                    session.Touch(new TouchEvent(finger, TouchPhase.Began, 1, 2));
                    break;
                case 6:
                    session.Touch(new TouchEvent(finger, TouchPhase.Held, 3, 4));
                    break;
                case 7:
                    session.Touch(new TouchEvent(finger, TouchPhase.Ended, 5, 6));
                    break;
                case 8:
                    session.Key(Key.Space, finger != 0);
                    break;
                case 9:
                    session.MemoryLow(finger == 0);
                    break;
                case 10:
                    game.Surface.LoseContextOnSwap = true;
                    break;
                case 11:
                    game.Surface.LoseContextOnAttach = true;
                    break;
                case 12:
                    game.Surface.FailSwap = true;
                    break;
                case 13:
                    session.Focus(finger != 0);
                    break;
                default:
                    Thread.Yield();
                    break;
            }
        }

        // Half of the runs close in whatever state they are in, half recover first and check that nothing was lost.
        if ((Hash64.Next(ref state) & 1) == 0)
        {
            session.Resume();
            session.SurfaceAvailable(9);
            for (int finger = 0; finger < 3; finger++)
            {
                session.Touch(new TouchEvent(finger, TouchPhase.Ended, 0, 0));
            }

            game.WaitReady();
            game.Surface.LoseContextOnSwap = game.Surface.LoseContextOnAttach = game.Surface.FailSwap = false;
            game.WaitFrames(4 + (2 * trace.FindAll(action => action == 5).Count)); // A queued tap takes two frames.
            Assert.Equal(game.Began, game.Finished, "a finger stayed down");
            Assert.False(game.Recorder.Saved, "not resumed");
            Assert.True(game.Surface.Attached, "no surface");
            Assert.True(game.Recorder.Count("reset") <= game.Surface.Losses, "too many resets");
        }

        game.Dispose();
        Assert.Equal(1, game.Surface.Disposals);
    }

    private sealed class Throwing : IWindowLifecycle
    {
        public void Suspending() => throw new InvalidOperationException("disk full");

        public void Resumed()
        {
        }

        public void MemoryLow(bool critical)
        {
        }

        public void GraphicsReset()
        {
        }
    }
}
