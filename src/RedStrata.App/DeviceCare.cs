using System;
using RedStrata.Platform;

namespace RedStrata.App;

/// <summary>
/// Feeds the <see cref="ViewGovernor"/> of a game on a touch device and draws fewer frames while the device is severely hot. On other windows
/// it does nothing.
/// </summary>
internal sealed class DeviceCare(IGameWindow window)
{
    /// <summary>A frame that took this much longer than its goal came late.</summary>
    private const double Late = 1.1;

    /// <summary>A display shows a frame for whole refreshes, so a limited frame may take one refresh longer: 24 per second are 20 at 60 Hz.</summary>
    private const double Refresh = 1.0 / 60;

    private readonly ISuspendableWindow? _window = window is ITouchWindow ? window as ISuspendableWindow : null;
    private double _start;
    private double _dt;

    /// <summary>Limit of the game before the heat, and the one set here. Null: it is not hot.</summary>
    private (int Before, int Set)? _heat;

    /// <summary>A frame begins, <paramref name="dt"/> seconds after the one before.</summary>
    public void Begin(double dt)
    {
        _start = window.TimeSeconds;
        _dt = dt;
    }

    /// <summary>The frame is drawn, and only the wait for the display follows.</summary>
    public void End(ViewGovernor? governor)
    {
        if (_window is null)
        {
            return;
        }

        ThermalLevel heat = _window.Thermal;
        if (governor is not null)
        {
            // A frame that came late was too much for the graphics chip, which the time spent in the game does not show.
            int limit = _window.MaxFrameRate;
            double due = limit > 0 ? (1.0 / Math.Min(limit, governor.FrameRate)) + Refresh : 1.0 / governor.FrameRate;
            governor.Update(_dt > Late * due ? _dt : window.TimeSeconds - _start, _dt, heat);
        }

        LimitFrames(_window, heat >= ThermalLevel.Severe);
    }

    private void LimitFrames(ISuspendableWindow screen, bool hot)
    {
        if (hot && _heat is null)
        {
            int before = screen.MaxFrameRate, limit = before > 0 ? Math.Min(before, ViewGovernor.HotRate) : ViewGovernor.HotRate;
            screen.MaxFrameRate = limit;
            _heat = (before, limit);
        }
        else if (!hot && _heat is { } heat)
        {
            _heat = null;
            if (screen.MaxFrameRate == heat.Set)
            {
                screen.MaxFrameRate = heat.Before; // Otherwise the game has chosen another limit meanwhile.
            }
        }
    }
}
