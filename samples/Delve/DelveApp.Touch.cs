using System;
using Delve.Game;
using RedStrata.App;
using RedStrata.App.Touch;
using RedStrata.Platform;

namespace Delve;

/// <summary>What a phone needs: touch controls, saving when the game leaves the screen, and less work when the device is slow or hot.</summary>
public sealed partial class DelveApp
{
    /// <summary>Goal of the governor. A test phone shows 60 frames per second and more.</summary>
    private const int PhoneFrameRate = 60;

    private ViewGovernor? _governor;
    private int _governorMax;
    private long _frameStart;
    private double _work;

    /// <summary>Jump, menu, tap to use and hold to dig are there without being asked. Without a touch screen this has no effect.</summary>
    private void SetUpTouch()
    {
        Input.Touch.SetStick(Key.W, Key.S, Key.A, Key.D, sprint: Key.LeftControl);
        Input.Touch.Add(new TouchButton("Bag", Key.E, TouchAnchor.TopRight, new TouchRect(80, 12, 56, 56)));
        Input.Touch.Add(new TouchButton("Sneak", Key.LeftShift, TouchAnchor.BottomRight, new TouchRect(48, 152, 56, 56)) { Toggle = true });
    }

    /// <summary>Draws the controls and keeps the hotbar free for fingers that select a slot.</summary>
    private void DrawTouch()
    {
        if (!Input.Touch.Available) return;
        (float x, float y, float w) = _overlay.Hotbar;
        (float left, float top, float width, _) = _ui.ToPixels(x, y, w, 0);
        Input.Touch.BeginReserve();
        Input.Touch.Reserve(left, top, width, Window.Height - top);
        Input.Touch.Draw(Hud);
    }

    /// <summary>The system may end the game while it is in the background.</summary>
    protected override void OnSuspend()
    {
        SaveGame();
        if (_stack.Top is SettingsScreen) SaveSettings();
        _flow.Suspend(); // matters only while a world is loading
        if (_game != null && !_stack.PausesGame) _stack.Push(new PauseScreen(this, _stack));
        Input.MenuOpen = _stack.IsOpen;
    }

    protected override void OnMemoryLow(bool critical)
    {
        _governor?.StepDown();
        if (critical) SaveGame();
    }

    /// <summary>The governor goes up to the render distance that the player has chosen.</summary>
    private ViewGovernor GovernorFor(int renderDistance)
    {
        if (_governor == null || _governorMax != renderDistance)
        {
            _governor = new ViewGovernor(DelveSettings.MinRenderDistance, renderDistance, PhoneFrameRate);
            _governorMax = renderDistance;
        }

        return _governor;
    }

    private void SpareThePhone(DelveGame game, double dt)
    {
        ViewGovernor governor = GovernorFor(_settings.RenderDistanceChunks);
        var window = Window as ISuspendableWindow;
        ThermalLevel heat = window?.Thermal ?? ThermalLevel.None;

        // A frame that came late was too much for the graphics chip, which the time spent in the game does not show.
        bool late = dt > 1.1 / governor.FrameRate;
        governor.Update(late ? dt : _work, dt, heat);
        game.Columns.Radius = governor.Radius;
        if (window != null) window.MaxFrameRate = heat >= ThermalLevel.Severe ? governor.FrameRate : 0;
    }
}
