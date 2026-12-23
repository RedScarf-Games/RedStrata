using System;
using RedStrata.Platform;

namespace RedStrata.App;

/// <summary>
/// Picks a view radius and a frame rate that a phone can keep. Give one to <see cref="GameApp.Governor"/> and apply <see cref="Radius"/> to the
/// view. It changes nothing by itself. Without <see cref="GameApp.Governor"/>, call <see cref="Update"/> every frame and set
/// <see cref="ISuspendableWindow.MaxFrameRate"/> too.
/// </summary>
public sealed class ViewGovernor
{
    internal const int HotRate = 24;
    private const double DownAfter = 3;
    private const double UpAfter = 30;
    private const double HotAgainAfter = 30;
    private const double Headroom = 0.25;

    /// <summary>A frame may take this much longer than its budget, so that timer noise does not count.</summary>
    private const double Tolerance = 1.05;

    /// <summary>Seconds over which frame times are averaged, so that one long frame does not count.</summary>
    private const double Smoothing = 0.5;

    private readonly int _min;
    private readonly int _max;
    private readonly int _normalRate;
    private double _average;
    private double _over;
    private double _spare;

    /// <summary>Time until heat takes the next step.</summary>
    private double _hot = DownAfter;

    /// <summary>Starts at <paramref name="maxRadius"/>. <paramref name="frameRate"/> is the goal while the device is not hot.</summary>
    public ViewGovernor(int minRadius, int maxRadius, int frameRate = 30)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frameRate, HotRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(minRadius, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRadius, minRadius);
        _min = minRadius;
        _max = maxRadius;
        Radius = maxRadius;
        _normalRate = frameRate;
        FrameRate = frameRate;
    }

    /// <summary>View radius in chunks, within the limits given to the constructor.</summary>
    public int Radius { get; private set; }

    /// <summary>The goal, or 24 from <see cref="ThermalLevel.Severe"/> on.</summary>
    public int FrameRate { get; private set; }

    /// <summary>
    /// One step down after 3 s over the frame budget, or after 3 s at <see cref="ThermalLevel.Moderate"/> or above and then every 30 s while
    /// it stays. One step up after 30 s in which a quarter of the budget was spare and the device was below that level.
    /// </summary>
    /// <param name="frameSeconds">
    /// Time the game needed for the frame, without waiting for the display or the frame limit; otherwise there is never spare time.
    /// </param>
    /// <param name="dt">Real time since the previous call.</param>
    /// <param name="thermal">How hot the device is.</param>
    public void Update(double frameSeconds, double dt, ThermalLevel thermal)
    {
        FrameRate = thermal >= ThermalLevel.Severe ? HotRate : _normalRate;
        if (!(frameSeconds >= 0 && double.IsFinite(frameSeconds) && dt > 0))
        {
            return;
        }

        dt = Math.Min(dt, FrameLoop.MaxFrameTime); // A stall is one bad frame, not three seconds of them.
        _average += (Math.Min(frameSeconds, FrameLoop.MaxFrameTime) - _average) * Math.Min(dt / Smoothing, 1);
        double budget = 1.0 / FrameRate;
        bool hot = thermal >= ThermalLevel.Moderate;
        _over = _average > budget * Tolerance ? _over + dt : 0;
        _spare = !hot && _average <= budget * (1 - Headroom) ? _spare + dt : 0;
        _hot = hot ? _hot - dt : DownAfter;

        if (_over >= DownAfter || _hot <= 0)
        {
            if (_hot <= 0)
            {
                _hot = HotAgainAfter;
            }

            StepDown();
        }
        else if (_spare >= UpAfter)
        {
            _spare = 0;
            Radius = Math.Min(Radius + 1, _max);
        }
    }

    /// <summary>One step down now, for <see cref="GameApp.OnMemoryLow"/>.</summary>
    public void StepDown()
    {
        _over = 0;
        _spare = 0;
        Radius = Math.Max(Radius - 1, _min);
    }
}
