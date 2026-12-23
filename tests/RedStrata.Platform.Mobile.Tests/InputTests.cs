using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Platform.Mobile;
using RedStrata.Testing;

namespace RedStrata.Platform.Mobile.Tests;

public sealed class InputTests
{
    [Test]
    public void ShortTapTakesTwoFrames()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            session.Touch(new TouchEvent(70, TouchPhase.Began, 10, 20));
            session.Touch(new TouchEvent(70, TouchPhase.Ended, 11, 21));
            window.PumpEvents();
            Assert.Equal(1, window.Touches.Length);
            Assert.Equal(TouchPhase.Began, window.Touches[0].Phase);
            window.PumpEvents();
            Assert.Equal(TouchPhase.Ended, window.Touches[0].Phase);
            Assert.Equal(11f, window.Touches[0].X);
            Assert.Equal(10f, window.Touches[0].StartX);
            window.PumpEvents();
            Assert.Equal(0, window.Touches.Length);
        }
    }

    [Test]
    public void InputBeforeTheWindowReachesTheFirstFrame()
    {
        var session = new MobileSession(new FakeSurface(), new RingLogSink(16));
        session.SurfaceAvailable(1);
        session.Touch(new TouchEvent(0, TouchPhase.Began, 1, 2));
        session.Key(Key.Space, true);
        using var window = (ITouchWindow)session.CreateWindow(new GameWindowOptions());
        Assert.Equal(0, window.Touches.Length);
        window.PumpEvents();
        Assert.Equal(TouchPhase.Began, window.Touches[0].Phase);
        Assert.True(window.WasKeyPressed(Key.Space));
    }

    [Test]
    public void TwoTapsOfOneFingerStayApart()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            for (int i = 0; i < 2; i++)
            {
                session.Touch(new TouchEvent(0, TouchPhase.Began, i, 0));
                session.Touch(new TouchEvent(0, TouchPhase.Ended, i, 0));
            }

            var phases = new List<TouchPhase>();
            for (int i = 0; i < 6; i++)
            {
                window.PumpEvents();
                foreach (TouchPoint point in window.Touches)
                {
                    phases.Add(point.Phase);
                }
            }

            Assert.SequenceEqual(new[] { TouchPhase.Began, TouchPhase.Ended, TouchPhase.Began, TouchPhase.Ended }, phases);
        }
    }

    [Test]
    public void MovesAreMergedAndClaimsStay()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            session.Touch(new TouchEvent(1, TouchPhase.Began, 0, 0));
            session.Touch(new TouchEvent(2, TouchPhase.Began, 5, 5));
            window.PumpEvents();
            window.ClaimTouch(window.Touches[1].Id);
            window.ClaimTouch(99);
            for (int i = 1; i <= 10_000; i++)
            {
                session.Touch(new TouchEvent(1, TouchPhase.Held, i, 0));
                session.Touch(new TouchEvent(2, TouchPhase.Held, 0, i));
            }

            window.PumpEvents();
            Assert.Equal(10_000f, window.Touches[0].X);
            Assert.Equal(10_000f, window.Touches[1].Y);
            Assert.False(window.Touches[0].Claimed);
            Assert.True(window.Touches[1].Claimed);
        }
    }

    [Test]
    public void FullQueueNeverLosesTheEnd()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            for (int id = 0; id < 12; id++)
            {
                session.Touch(new TouchEvent(id, TouchPhase.Began, 0, 0));
            }

            window.PumpEvents();
            Assert.Equal(10, window.Touches.Length, "only ten fingers");

            // A flood of taps of one finger fills the queue while nine others are down.
            for (int i = 0; i < 1000; i++)
            {
                session.Touch(new TouchEvent(9, TouchPhase.Ended, 0, 0));
                session.Touch(new TouchEvent(9, TouchPhase.Began, 0, 0));
                session.Touch(new TouchEvent(9, TouchPhase.Held, i, 0));
            }

            for (int id = 0; id < 10; id++)
            {
                session.Touch(new TouchEvent(id, TouchPhase.Held, 7, 7));
                session.Touch(new TouchEvent(id, TouchPhase.Ended, float.NaN, 0));
            }

            for (int i = 0; i < 600; i++)
            {
                window.PumpEvents();
            }

            Assert.Equal(0, window.Touches.Length);
        }
    }

    [Test]
    public void BadEventsAreIgnored()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            session.Touch(new TouchEvent(1, TouchPhase.Held, 0, 0));
            session.Touch(new TouchEvent(1, TouchPhase.Ended, 0, 0));
            session.Touch(new TouchEvent(2, TouchPhase.Began, float.NaN, 0));
            session.Touch(new TouchEvent(3, (TouchPhase)200, 0, 0));
            session.Key((Key)9999, true);
            session.Key((Key)(-1), true);
            session.SurfaceAvailable(0);
            window.PumpEvents();
            Assert.Equal(0, window.Touches.Length);
            Assert.False(window.IsKeyDown((Key)9999));
        }
    }

    [Test]
    public void SuspendCancelsTouchesAndReleasesKeys()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            session.Touch(new TouchEvent(1, TouchPhase.Began, 0, 0));
            session.Key(Key.W, true);
            window.PumpEvents();
            Assert.True(window.IsKeyDown(Key.W));
            session.Suspend();
            session.Touch(new TouchEvent(2, TouchPhase.Began, 0, 0));
            session.Resume();
            session.Touch(new TouchEvent(1, TouchPhase.Ended, 0, 0));
            window.PumpEvents();
            Assert.Equal(1, window.Touches.Length);
            Assert.Equal(TouchPhase.Cancelled, window.Touches[0].Phase);
            Assert.False(window.IsKeyDown(Key.W));
        }
    }

    [Test]
    public void SuspendDropsInputTheGameHasNotSeen()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            session.Touch(new TouchEvent(1, TouchPhase.Began, 3, 4));
            window.PumpEvents();
            session.Touch(new TouchEvent(1, TouchPhase.Ended, 5, 6));
            session.Touch(new TouchEvent(1, TouchPhase.Began, 7, 8));
            session.Touch(new TouchEvent(2, TouchPhase.Began, 0, 0));
            session.Touch(new TouchEvent(2, TouchPhase.Ended, 0, 0));
            session.Text("abc");
            session.Suspend();
            session.Resume();
            window.PumpEvents();
            Assert.Equal(1, window.Touches.Length);
            Assert.Equal(TouchPhase.Cancelled, window.Touches[0].Phase);
            Assert.Equal(3f, window.Touches[0].X);
            Assert.Equal("", Typed(window));
            window.PumpEvents();
            Assert.Equal(0, window.Touches.Length);
        }
    }

    [Test]
    public void KeysAndText()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            session.Key(Key.Escape, true);
            session.Key(Key.Escape, false);
            session.Text("a\nb\b\t\u0001");
            window.PumpEvents();
            Assert.True(window.WasKeyPressed(Key.Escape));
            Assert.False(window.IsKeyDown(Key.Escape));
            Assert.Equal("a\rb\b", Typed(window));
            window.PumpEvents();
            Assert.False(window.WasKeyPressed(Key.Escape));
            Assert.Equal("", Typed(window));

            session.Text(new string('x', 31) + "\U0001F600" + new string('y', 1000));
            window.PumpEvents();
            Assert.Equal(new string('x', 31), Typed(window));
            window.PumpEvents();
            Assert.Equal("\U0001F600" + new string('y', 30), Typed(window));
            int total = 0;
            for (int i = 0; i < 20; i++)
            {
                window.PumpEvents();
                total += Typed(window).Length;
            }

            Assert.Equal(TextCapacity - 31 - 32, total);
        }
    }

    [Test]
    public void MetricsThermalFocusAndKeyboard()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            var changes = new List<bool>();
            session.TextInputChanged += changes.Add;
            session.Metrics(2.5f, new SafeInsets(10, -5, float.NaN, 1e9f), 300, 90);
            session.Thermal((ThermalLevel)250);
            session.Focus(false);
            window.PumpEvents();
            Assert.Equal(2.5f, window.Density);
            Assert.Equal(new SafeInsets(10, 0, 0, 8192), window.SafeArea);
            Assert.Equal(300f, window.KeyboardInset);
            Assert.Equal(ThermalLevel.Critical, ((ISuspendableWindow)window).Thermal);
            Assert.False(window.Focused);
            session.Metrics(-1, default, 0, 0);
            window.PumpEvents();
            Assert.Equal(2.5f, window.Density);

            window.TextInputActive = true;
            window.TextInputActive = true;
            session.KeyboardClosed();
            window.PumpEvents();
            Assert.False(window.TextInputActive);
            window.TextInputActive = true;
            window.Dispose();
            Assert.SequenceEqual(new[] { true, true, false }, changes);
        }
    }

    [Test]
    public void SwapIntervalKeepsTheFrameLimit()
    {
        var surface = new FakeSurface();
        var session = new MobileSession(surface, new RingLogSink(8));
        session.SurfaceAvailable(1);
        using IGameWindow window = session.CreateWindow(new GameWindowOptions());
        var limited = (ISuspendableWindow)window;
        Assert.Equal((nint)42, window.GetProcAddress("glClear"));
        foreach ((int refresh, int limit, int expected) in new[] { (60, 0, 1), (60, 30, 2), (61, 30, 2), (90, 30, 3), (120, 30, 4), (60, 24, 3), (60, 120, 1) })
        {
            session.Metrics(1, default, 0, refresh);
            limited.MaxFrameRate = limit;
            window.PumpEvents();
            window.SwapBuffers();
            Assert.Equal(expected, surface.LastInterval, $"{refresh} Hz, limit {limit}");
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => limited.MaxFrameRate = -1);
    }

    [Test]
    public void FramesAllocateNothing()
    {
        (MobileSession session, ITouchWindow window) = Open();
        using (window)
        {
            Span<char> typed = stackalloc char[32];
            using (NoGcScope.Enter())
            {
                long before = 0;
                for (int i = -100; i < 1000; i++)
                {
                    if (i == 0)
                    {
                        before = GC.GetAllocatedBytesForCurrentThread();
                    }

                    session.Touch(new TouchEvent(1, (i & 3) == 0 ? TouchPhase.Began : (i & 3) == 3 ? TouchPhase.Ended : TouchPhase.Held, i, i));
                    session.Key(Key.A, (i & 1) == 0);
                    session.Text("z");
                    window.PumpEvents();
                    _ = window.Touches.Length;
                    _ = window.ReadTypedChars(typed);
                    window.SwapBuffers();
                }

                Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
            }
        }
    }

    [Test]
    public void WorkerSuggestion()
    {
        Assert.Equal(2, MobileThreads.SuggestWorkers([]));
        Assert.Equal(3, MobileThreads.SuggestWorkers([1800, 1800, 1800, 1800, 2400, 2400, 2400, 3000]));
        Assert.Equal(2, MobileThreads.SuggestWorkers([1800, 1800, 1800, 1800, 1800, 1800, 2400, 2400]));
        Assert.Equal(4, MobileThreads.SuggestWorkers([2000, 2000, 2000, 2000, 2000, 2000, 2000, 2000]));
        Assert.Equal(3, MobileThreads.SuggestWorkers([2000, 0, 2000, 2000, 2000, -1]));
    }

    [Test]
    public void MouseActsAsOneFinger()
    {
        var mouse = new Mouse();
        using var window = (ITouchWindow)TouchSimulation.Wrap(_ => mouse, 2.6f, new SafeInsets(1, 2, 3, 4))(new GameWindowOptions());
        Assert.Equal(2.6f, window.Density);
        Assert.Equal(new SafeInsets(1, 2, 3, 4), window.SafeArea);

        mouse.Down = mouse.Pressed = false;
        window.PumpEvents();
        Assert.Equal(0, window.Touches.Length);

        mouse.Pressed = true; // A click within one frame.
        window.PumpEvents();
        Assert.Equal(TouchPhase.Began, window.Touches[0].Phase);
        mouse.Pressed = false;
        window.PumpEvents();
        Assert.Equal(TouchPhase.Ended, window.Touches[0].Phase);
        window.PumpEvents();
        Assert.Equal(0, window.Touches.Length);

        mouse.Pressed = mouse.Down = true;
        window.PumpEvents();
        mouse.Pressed = false;
        window.PumpEvents();
        Assert.Equal(TouchPhase.Held, window.Touches[0].Phase);
        Assert.False(window.IsMouseDown(MouseButton.Left));
    }

    private const int TextCapacity = 256;

    private static (MobileSession Session, ITouchWindow Window) Open()
    {
        var session = new MobileSession(new FakeSurface(), new RingLogSink(8));
        session.SurfaceAvailable(1);
        return (session, (ITouchWindow)session.CreateWindow(new GameWindowOptions()));
    }

    private static string Typed(IGameWindow window)
    {
        Span<char> buffer = stackalloc char[64];
        return new string(buffer[..window.ReadTypedChars(buffer)]);
    }

    private sealed class Mouse : IGameWindow
    {
        public bool Down;
        public bool Pressed;

        public int Width => 100;

        public int Height => 100;

        public bool CloseRequested => false;

        public bool Focused => true;

        public bool MouseCaptured { get; set; }

        public (double X, double Y) MouseDelta => default;

        public (double X, double Y) MousePosition => (4, 5);

        public double WheelDelta => 0;

        public double TimeSeconds => 0;

        public void PumpEvents()
        {
        }

        public void SwapBuffers()
        {
        }

        public void SetTitle(string title)
        {
        }

        public bool IsKeyDown(Key key) => false;

        public bool WasKeyPressed(Key key) => false;

        public bool IsMouseDown(MouseButton button) => button == MouseButton.Left && Down;

        public bool WasMousePressed(MouseButton button) => button == MouseButton.Left && Pressed;

        public int ReadTypedChars(Span<char> output) => 0;

        public nint GetProcAddress(string name) => 0;

        public void Dispose()
        {
        }
    }
}
