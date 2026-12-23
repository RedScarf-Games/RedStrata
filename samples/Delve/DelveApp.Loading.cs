using System;
using Delve.Game;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.View;
using RedStrata.World;

namespace Delve;

/// <summary>
/// Opens the worlds that the menus choose, in the order of <see cref="LoadingFlow"/>. The menu stays open below the loading screen and is there
/// again after a failure or Back.
/// </summary>
public sealed partial class DelveApp
{
    /// <summary>
    /// Render distance while the loading screen is shown, so that the ground around the player comes first and the view tells when all of it is
    /// there. It is the smallest one that a player can choose.
    /// </summary>
    private const int NearChunks = DelveSettings.MinRenderDistance;

    private LoadingScreen? _loading;
    private LoadingFlow _flow = new();
    private SavedWorld? _toOpen;

    private void BeginLoading(SavedWorld world)
    {
        _status = null;
        _toOpen = world;
        _flow = new LoadingFlow();
        _loading = new LoadingScreen(world.Name, _flow.Cancel);
        _stack.Push(_loading);
    }

    /// <summary>Call at the end of a frame's work, so that nothing pressed in it reaches the world.</summary>
    private void StepLoading(LoadingScreen screen, double dt)
    {
        bool ready = _game != null && _view is { IsComplete: true };
        if (_game != null && _view != null) screen.Progress = ready ? 1 : NearProgress(_game, _view);
        switch (_flow.Next(dt, screen.Drawn, _game != null, ready))
        {
            case LoadingStep.Open:
                OpenGame(_toOpen!.Directory, _toOpen.Seed, _toOpen);
                if (_game != null) _game.Columns.Radius = NearChunks;
                break;
            case LoadingStep.Leave:
                CloseGame(); // If it did not open, _status says why.
                _loading = null;
                _stack.Pop();
                break;
            case LoadingStep.Play:
                EnterWorld();
                break;
            case LoadingStep.Pause:
                EnterWorld();
                _stack.Push(new PauseScreen(this, _stack));
                break;
        }
    }

    private void EnterWorld()
    {
        if (_flow.TimedOut) Log.Warn($"The surroundings were not ready after {LoadingFlow.LongestWait} s.");
        _loading = null;
        _stack.Clear();
        ApplyToRuntime(); // the render distance of the player
    }

    /// <summary>Part of the near surroundings that is lit and built, below 1.</summary>
    private static float NearProgress(DelveGame game, WorldView view)
    {
        const int lit = NearChunks + 1; // a section is built once its neighbours are ready
        const int columns = (2 * lit + 1) * (2 * lit + 1);
        ChunkPos at = WorldLayout.ChunkOf(game.Player.Feet.FloorToCell());
        int ready = 0;
        for (int z = -lit; z <= lit; z++)
        for (int x = -lit; x <= lit; x++)
        {
            if (game.Columns.IsReady(at.X + x, at.Z + z)) ready++;
        }

        int sections = (2 * NearChunks + 1) * (2 * NearChunks + 1) * WorldLayout.Standard.SectionCount;
        return Math.Min(0.5f * ((float)ready / columns + (float)view.ResidentCount / sections), 0.99f);
    }
}
