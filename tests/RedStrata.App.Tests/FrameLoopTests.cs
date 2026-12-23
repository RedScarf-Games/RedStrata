using System;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class FrameLoopTests
{
    private sealed class Counter : IFrameCallbacks
    {
        public int Frames, Steps, Draws, Lasts;
        public double Dt, StepDt, SimTime;

        public void Frame(double dt)
        {
            Frames++;
            Dt = dt;
        }

        public void Step(double dt)
        {
            Steps++;
            StepDt = dt;
            SimTime += dt;
        }

        public void Draw() => Draws++;

        public void Drawn(bool last) => Lasts += last ? 1 : 0;
    }

    private static (FakeWindow, Counter, FrameLoop) Make(int steps, double seconds = 0)
    {
        var window = new FakeWindow();
        var counter = new Counter();
        var loop = new FrameLoop(window, new InputMap(), counter, steps, true, seconds);
        loop.Start();
        return (window, counter, loop);
    }

    [Test]
    public void TwentyStepsPerSecondAtSixtyFrames()
    {
        var (window, c, loop) = Make(20);
        for (int i = 1; i <= 600; i++)
        {
            window.TimeSeconds = 100 + i / 60.0;
            Assert.True(loop.RunFrame());
            Assert.Equal(i / 3, c.Steps, $"frame {i}");
            Assert.Near(i % 3 / 3.0, loop.StepAlpha, 1e-6, $"frame {i}");
        }

        Assert.Equal(0.05, c.StepDt);
        Assert.Near(1 / 60.0, c.Dt, 1e-9);
        Assert.Near(10, loop.Elapsed, 1e-9);
        Assert.Equal(600L, loop.FrameCount);
    }

    [Test]
    public void SlowFramesRunSeveralSteps()
    {
        var (window, c, loop) = Make(60);
        window.TimeSeconds += 0.1;
        loop.RunFrame();
        Assert.Equal(6, c.Steps);
        window.TimeSeconds += 0.025;
        loop.RunFrame();
        Assert.Equal(7, c.Steps);
        Assert.Near(0.5, loop.StepAlpha, 1e-6);
    }

    [Test]
    public void AStallAddsAtMostAQuarterSecond()
    {
        var (window, c, loop) = Make(20);
        window.TimeSeconds += 30;
        loop.RunFrame();
        Assert.Equal(5, c.Steps);
        Assert.Equal(0.25, c.Dt);
        Assert.Near(30, loop.Elapsed, 1e-9);
        loop.RunFrame(); // Nothing is caught up later.
        Assert.Equal(5, c.Steps);
        window.TimeSeconds -= 1; // A clock that jumps back.
        loop.RunFrame();
        Assert.Equal(0.0, c.Dt);
    }

    [Test]
    public void ZeroStepsPerSecond()
    {
        var (window, c, loop) = Make(0);
        window.TimeSeconds += 1;
        loop.RunFrame();
        Assert.Equal("1 0 1", $"{c.Frames} {c.Steps} {loop.StepAlpha}");
    }

    [Test]
    public void AMinimisedWindowIsNotDrawn()
    {
        var (window, c, loop) = Make(20);
        window.Width = 0;
        window.TimeSeconds += 0.1;
        loop.RunFrame();
        window.Width = 5;
        window.Height = 0;
        loop.RunFrame();
        Assert.Equal("2 2 0 0 0", $"{c.Frames} {c.Steps} {c.Draws} {window.Swaps} {loop.FrameCount}");
        window.Height = 5;
        loop.RunFrame();
        Assert.Equal("3 1 1 1", $"{c.Frames} {c.Draws} {window.Swaps} {loop.FrameCount}");
    }

    [Test]
    public void TheEndIsAWholeFrame()
    {
        var (window, c, loop) = Make(20, seconds: 2);
        window.TimeSeconds += 1.9;
        Assert.True(loop.RunFrame());
        window.TimeSeconds += 0.1;
        Assert.False(loop.RunFrame());
        Assert.Equal("2 2 1", $"{c.Frames} {c.Draws} {c.Lasts}");

        (window, c, loop) = Make(20);
        window.CloseAtNextPump = true;
        Assert.False(loop.RunFrame());
        Assert.Equal("1 1 1", $"{c.Frames} {c.Draws} {c.Lasts}");
    }

    [Test]
    public void FramesDoNotAllocate()
    {
        var window = new FakeWindow();
        var input = new InputMap();
        var app = new Player(input);
        var loop = new FrameLoop(window, input, app, 20, true, 0);
        loop.Start();
        void Frames()
        {
            for (int i = 0; i < 500; i++)
            {
                window.TimeSeconds += 0.03;
                window.Calls.Clear();
                window.Move(1, 1);
                if (i % 2 == 0)
                {
                    window.Press(Key.W);
                }
                else
                {
                    window.Release(Key.W);
                }

                loop.RunFrame();
            }
        }

        using NoGcScope scope = NoGcScope.Enter();
        Frames();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames();
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(app.Walked > 0 && app.Turned > 0);
    }

    private sealed class Player(InputMap input) : IFrameCallbacks
    {
        private readonly InputAction _ahead = input.Bind(Key.W), _back = input.Bind(Key.S);

        public double Walked, Turned;

        public void Frame(double dt) => Turned += input.LookX;

        public void Step(double dt) => Walked += InputMap.Axis(_ahead, _back);

        public void Draw()
        {
        }

        public void Drawn(bool last)
        {
        }
    }
}
