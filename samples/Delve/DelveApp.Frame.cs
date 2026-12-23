using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Delve.Game;
using RedStrata.Platform;
using RedStrata.UI;

namespace Delve;

/// <summary>Per-frame input, screens, game stepping and event dispatch.</summary>
public sealed partial class DelveApp
{
    private const double PitchLimit = 1.55;

    protected override void OnFrame(double dt)
    {
        _frameStart = Stopwatch.GetTimestamp();
        CountFrame(dt);
        _ui.BeginFrame(Window, dt, attended: !Unattended); // the user's mouse must not change the picture
        bool wasOpen = _stack.IsOpen;
        _stack.Update(_ui, dt);
        if (_game != null)
        {
            HandleGameKeys(_game, wasOpen);
        }

        Input.MenuOpen = _stack.IsOpen;
        Input.TextInput = _ui.IsTyping;

        PlayerView view = default;
        double daylight = 1.0;
        DelveGame? game = _game;
        if (game != null && _view != null)
        {
            if (!_stack.PausesGame)
            {
                game.Update(dt, ReadInput());
            }

            if (Input.Touch.Available && _loading == null) SpareThePhone(game, dt); // While it loads, slow frames say nothing about the game.
            view = game.Player;
            daylight = game.Clock.Daylight;
            if (_loading == null) DrainEvents(game, in view);
            _view.Update(view.Eye); // also while paused: a larger render distance fills in behind the menu
        }

        _audio.Update(dt, in view, game == null || _stack.PausesGame, daylight);
        if (_loading is { } loading)
        {
            StepLoading(loading, dt);
            Input.MenuOpen = _stack.IsOpen;
        }
        else
        {
            _overlay.Update(dt);
        }
    }

    private void CountFrame(double dt)
    {
        _fpsFrames++;
        _fpsTime += dt;
        if (_fpsTime >= 1.0)
        {
            _fps = _fpsFrames / _fpsTime;
            _fpsFrames = 0;
            _fpsTime = 0;
        }
    }

    /// <summary>Opens the game's screens; the other keys work only without a screen.</summary>
    private void HandleGameKeys(DelveGame game, bool wasOpen)
    {
        if (_inventoryKey.Pressed && _stack.Top is InventoryScreen or FurnaceScreen)
        {
            _stack.Pop();
            return;
        }

        if (_stack.IsOpen)
        {
            return;
        }

        if (_menuKey.Pressed && !wasOpen) // The UI does not see the menu button of a touch screen. If a screen was open, the key has closed it.
        {
            SaveGame();
            _stack.Push(new PauseScreen(this, _stack));
            return;
        }

        if (_inventoryKey.Pressed)
        {
            _stack.Push(new InventoryScreen(game, _stack));
            return;
        }

        if (_debugKey.Pressed) _showDebug = !_showDebug;
        if (_screenshotKey.Pressed) RequestScreenshot(Path.Combine(_savesRoot,
            "delve-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".png"));

        for (int i = 0; i < _slotKeys.Length; i++)
        {
            if (_slotKeys[i].Pressed) game.SelectSlot(i);
        }

        if (Input.Wheel != 0)
        {
            int step = Input.Wheel > 0 ? -1 : 1;
            game.SelectSlot((game.SelectedSlot + step + DelveGame.SlotCount) % DelveGame.SlotCount);
        }
    }

    private PlayerInput ReadInput()
    {
        if (_stack.IsOpen)
        {
            return new PlayerInput(_yaw, _pitch, false, false, false, false, false, false);
        }

        if (_autoplay != null)
        {
            PlayerInput scripted = _autoplay.Step(Elapsed);
            _yaw = _autoplay.Yaw;
            _pitch = _autoplay.Pitch;
            return scripted;
        }

        _yaw -= Input.LookX * _settings.MouseSensitivity; // right-handed Y-up: turning right decreases yaw
        _pitch = Math.Clamp(_pitch - Input.LookY * _settings.MouseSensitivity, -PitchLimit, PitchLimit);
        return new PlayerInput(_yaw, _pitch, _forward.Held, _back.Held, _left.Held, _right.Held, _jump.Held, _sprint.Held,
            Attack: _attack.Held, Use: _use.Pressed, Sneak: _sneak.Held,
            MoveX: Input.Touch.MoveX, MoveY: Input.Touch.MoveY);
    }

    private void DrainEvents(DelveGame game, in PlayerView view)
    {
        _audio.SetListener(in view);
        while (game.Events.TryPop(out GameEvent e))
        {
            _audio.OnEvent(in e);
            switch (e.Kind)
            {
                case GameEventKind.Toast:
                    if (e.Text != null) _overlay.PushToast(e.Text);
                    break;
                case GameEventKind.StationOpened:
                    if (e.A == (int)CraftStation.Furnace)
                    {
                        if (_stack.Top is not FurnaceScreen) _stack.Push(new FurnaceScreen(game, _stack));
                    }
                    else if (_stack.Top is not InventoryScreen)
                    {
                        _stack.Push(new InventoryScreen(game, _stack));
                    }

                    break;
                case GameEventKind.PlayerDied:
                    if (_stack.Top is not DeathScreen) _stack.Push(new DeathScreen(this));
                    break;
                case GameEventKind.Won:
                    if (_stack.Top is not WinScreen) _stack.Push(new WinScreen(this));
                    break;
            }
        }
    }
}
