using System.Collections.Generic;
using Delve.Game;
using RedStrata.Gameplay;

namespace Delve;

/// <summary>What the menu screens can ask of the application.</summary>
internal interface IAppActions
{
    DelveSettings Settings { get; }

    /// <summary>Called after settings were edited; the app saves and applies them.</summary>
    void ApplySettings();

    IReadOnlyList<SavedWorld> ListSaves();

    void NewWorld(string name, ulong seed);

    void ContinueWorld(SavedWorld world);

    void Respawn();

    void ContinueAfterWin();

    /// <summary>Saves and returns to the main menu.</summary>
    void QuitToMenu();

    void Quit();

    /// <summary>Message to show on the main menu, or null.</summary>
    string? StatusMessage { get; }
}
