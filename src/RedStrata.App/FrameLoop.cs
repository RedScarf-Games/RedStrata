using System;
using System.Threading;
using RedStrata.Platform;

namespace RedStrata.App;

/// <summary>
/// The rules of a frame: input, clock, fixed steps, drawing and the end of a run. It runs one frame per call, because some platforms call the
/// game once per frame instead of letting it loop. Needs no graphics.
/// </summary>
internal sealed class FrameLoop(IGameWindow window, InputMap input, IFrameCallbacks app, int stepsPerSecond, bool escapeQuits, double seconds)
{
    /// <summary>Longest time one frame can add. After a stall the game slows down instead of running hundreds of steps.</summary>
    internal const double MaxFrameTime = 0.25;

    private const int MinimisedSleepMs = 10;

    /// <summary>Lets a step run when only rounding is missing.</summary>
    private const double Rounding = 1e-9;

    private readonly double _step = stepsPerSecond > 0 ? 1.0 / stepsPerSecond : 0;
    private double _start;
    private double _previous;
    private double _pending;

    /// <summary>No frame follows the current one.</summary>
    public bool Ending { get; private set; }

    /// <summary>1 without steps: the latest state is then the only one.</summary>
    public double StepAlpha { get; private set; } = stepsPerSecond > 0 ? 0 : 1;

    public long FrameCount { get; private set; }

    /// <summary>Real time from <see cref="Start"/> to the begin of the current frame.</summary>
    public double Elapsed { get; private set; }

    public void Quit() => Ending = true;

    /// <summary>Starts the clock. Time spent on loading before does not count.</summary>
    public void Start()
    {
        _start = window.TimeSeconds;
        _previous = _start;
        input.Attach(window, seconds > 0);
    }

    /// <summary>The time since the begin of this frame does not count for the next one.</summary>
    public void SkipTime() => _previous = window.TimeSeconds;

    /// <summary>Runs one frame. Returns false when it was the last one.</summary>
    public bool RunFrame()
    {
        window.PumpEvents();
        double now = window.TimeSeconds;
        double dt = Math.Clamp(now - _previous, 0, MaxFrameTime);
        _previous = now;
        Elapsed = now - _start;
        Ending |= input.BeginFrame(escapeQuits) || window.CloseRequested || (seconds > 0 && Elapsed >= seconds);

        app.Frame(dt);
        if (_step > 0)
        {
            RunSteps(dt);
        }

        if (window.Width > 0 && window.Height > 0)
        {
            app.Draw();
            FrameCount++;
            app.Drawn(Ending);
            window.SwapBuffers();
        }
        else
        {
            Thread.Sleep(MinimisedSleepMs); // Nothing to draw and no vsync to wait for.
        }

        return !Ending;
    }

    /// <summary>Brings <see cref="Elapsed"/> up to date after the last frame.</summary>
    public void Stop() => Elapsed = window.TimeSeconds - _start;

    private void RunSteps(double dt)
    {
        _pending += dt;
        while (_pending >= _step - Rounding)
        {
            _pending = Math.Max(_pending - _step, 0);
            input.BeginStep();
            app.Step(_step);
            input.EndStep();
        }

        StepAlpha = Math.Min(_pending / _step, 1);
    }
}
