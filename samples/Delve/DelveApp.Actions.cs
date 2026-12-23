using System;
using System.Collections.Generic;
using System.IO;
using Delve.Game;
using Delve.Render;
using RedStrata.Gameplay;
using RedStrata.Storage;
using RedStrata.View;

namespace Delve;

/// <summary>Menu actions, game open/close and settings plumbing.</summary>
public sealed partial class DelveApp : IAppActions
{
    DelveSettings IAppActions.Settings => _settings;

    string? IAppActions.StatusMessage => _status;

    void IAppActions.ApplySettings()
    {
        SaveSettings();
        ApplyToRuntime();
    }

    private void SaveSettings()
    {
        _settings.Clamp();
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (IOException ex)
        {
            Log.Warn("Could not save settings.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            Log.Warn("Could not save settings.", ex);
        }
    }

    IReadOnlyList<SavedWorld> IAppActions.ListSaves() => _catalog.List();

    void IAppActions.NewWorld(string name, ulong seed)
    {
        SavedWorld world;
        try
        {
            world = _catalog.Create(name, seed);
        }
        catch (IOException ex)
        {
            Log.Warn("Could not create the world '" + name + "'.", ex);
            _status = "The world could not be created";
            return;
        }

        BeginLoading(world);
    }

    void IAppActions.ContinueWorld(SavedWorld world) => BeginLoading(world);

    void IAppActions.Respawn()
    {
        _game?.Respawn();
        _stack.Clear();
    }

    void IAppActions.ContinueAfterWin()
    {
        _game?.ContinueAfterWin();
        _stack.Clear();
    }

    void IAppActions.QuitToMenu()
    {
        CloseGame();
        ShowMainMenu();
    }

    void IAppActions.Quit()
    {
        Quit();
    }

    /// <summary>Pushes new settings into the runtime objects that cache them.</summary>
    private void ApplyToRuntime()
    {
        _audio.ApplySettings(_settings);
        if (_game != null && _view != null)
        {
            _game.Columns.Radius = Input.Touch.Available ? GovernorFor(_settings.RenderDistanceChunks).Radius : _settings.RenderDistanceChunks;
        }
    }

    private void ShowMainMenu()
    {
        _stack.Clear();
        _stack.Push(new MainMenuScreen(this, _stack));
    }

    /// <summary>Opens a world. On failure no world is open and <see cref="_status"/> says why.</summary>
    /// <param name="dir">Save directory.</param>
    /// <param name="seed">World seed.</param>
    /// <param name="world">Entry in the list of worlds; null for a directory from the command line.</param>
    private void OpenGame(string dir, ulong seed, SavedWorld? world)
    {
        DelveGame game;
        try
        {
            game = Own(DelveGame.Open(dir, seed, Log, Platform.WorkerThreads));
        }
        catch (WorldOpenException ex)
        {
            Log.Warn("Could not open world '" + dir + "'.", ex);
            _status = ex.Reason switch
            {
                WorldOpenError.InUse => "This save is already open in another Delve",
                WorldOpenError.Damaged => "This save is damaged",
                WorldOpenError.Incompatible => "This save has another seed or is from another Delve version",
                _ => "This save cannot be read or written right now",
            };
            return;
        }

        _status = null;
        if (game.DamagedRecordCopy != null)
        {
            _overlay.PushToast("Your character data is damaged. You start anew.", 20);
            _overlay.PushToast("A copy of the old data is in the save folder.", 20);
        }

        _game = game;
        _gameDir = dir;
        _savedWorld = world;
        _appearance = new BlockAppearance(game.Content, game.Materials);
        _entityDrawer = new EntityDrawer(new MobModels(), _appearance);
        _view = Own(new WorldView(Renderer, game.Columns, new BlockLooks(_appearance.Resolve), new WorldViewOptions { Logger = Log }));
        _yaw = game.Player.Yaw;
        _pitch = game.Player.Pitch;
        ApplyToRuntime();
        if (world != null) _catalog.Touch(world);
    }

    /// <summary>Saves while the game goes on. After a failure the next save may work, so it is only logged; the HUD shows it like that of an autosave.</summary>
    private void SaveGame()
    {
        if (_game == null)
        {
            return;
        }

        SaveReport saved = _game.Save();
        if (!saved.Ok)
        {
            Log.Error("The world '" + _gameDir + "' was not saved completely: " + saved.Error);
        }
    }

    private void CloseGame()
    {
        if (_game == null || _view == null)
        {
            return;
        }

        SaveReport saved = _game.Save();
        if (!saved.Ok)
        {
            Fail("The world '" + _gameDir + "' was not saved completely: " + saved.Error);
            _status = "The world was not saved completely";
        }

        Release(_view);
        Release(_game);
        _view = null;
        _game = null;
        _appearance = null;
        _entityDrawer = null;
        if (_savedWorld != null) _catalog.Touch(_savedWorld);
    }
}
