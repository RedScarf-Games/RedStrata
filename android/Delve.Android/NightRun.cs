#if RS_MEASURE
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using Delve.Game;
using RedStrata.Gameplay;

namespace Delve.Android;

/// <summary>
/// For measurements: turns a test world into night and puts a furnace, logs and coal into the first slots, so that crafting, smelting and
/// mobs can be seen without playing for a quarter of an hour. Changes that world for good.
/// </summary>
internal static class NightRun
{
    public const string Argument = "--measure-night";

    /// <summary>Late in the night: time of day 0.9.</summary>
    private const long NightTick = (GameClock.TicksPerDay * 9 / 10) - GameClock.StartOffsetTicks;

    /// <param name="directory">Save directory of an existing world.</param>
    /// <param name="seed">Its seed.</param>
    public static int Run(string directory, ulong seed, Action<string> print)
    {
        using var game = DelveGame.Open(directory, seed);
        Tick(game) = NightTick;
        game.Inventory.Set(0, default);
        game.Inventory.Set(1, default);
        game.Inventory.Set(2, default);
        game.Inventory.Add(new ItemId(DelveItems.Furnace), 1);
        game.Inventory.Add(new ItemId(DelveItems.Log), 12);
        game.Inventory.Add(new ItemId(DelveItems.Coal), 6);
        SaveReport saved = game.Save();
        print(string.Create(CultureInfo.InvariantCulture, $"night: saved={saved.Ok} timeOfDay={game.Clock.TimeOfDay:F2} {saved.Error}"));
        return saved.Ok ? 0 : 1;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_tick")]
    private static extern ref long Tick(DelveGame game);
}
#endif
