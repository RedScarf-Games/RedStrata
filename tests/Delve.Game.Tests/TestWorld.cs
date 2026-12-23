using System;
using System.IO;
using Delve.Game;

namespace Delve.Game.Tests;

/// <summary>Helpers that create throw-away saves for game tests.</summary>
internal static class TestWorld
{
    /// <summary>Creates a fresh, empty save directory under the temp folder.</summary>
    public static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "delve-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Opens a game in a new save directory.</summary>
    public static DelveGame Open(ulong seed = 1234) => DelveGame.Open(NewDir(), seed);

    /// <summary>Input with no keys held and the given look direction.</summary>
    public static PlayerInput Idle(double yaw = 0, double pitch = 0) =>
        new(yaw, pitch, false, false, false, false, false, false);

    /// <summary>Advances the game by whole seconds with no input.</summary>
    public static void Idle(DelveGame game, double seconds, double yaw = 0, double pitch = 0)
    {
        PlayerInput input = Idle(yaw, pitch);
        for (int i = 0; i < seconds * 60; i++) game.Update(DelveGame.Step, input);
    }

    /// <summary>Deletes a save directory, ignoring failures.</summary>
    public static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
