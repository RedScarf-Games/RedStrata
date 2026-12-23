#if RS_MEASURE
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Delve.Game;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform.Android;
using RedStrata.View;

namespace Delve.Android;

/// <summary>
/// Reads what the frame probe asks for. The sample keeps it private, so a measurement build looks in. Nothing is changed, unless mobs were
/// asked for: then a ring of harmless animals is put around the player once, to see frame times with mobs on screen.
/// </summary>
internal sealed class FrameStateOfDelve(DelveApp app, bool spawnMobs, bool soak)
{
    public const string MobsArgument = "--measure-mobs";

    private const int SpawnedMobs = 32;
    private bool _spawned;
    private readonly SoakRun? _soak = soak ? new SoakRun(app) : null;

    // The type of the loading screen is private to the sample, so an accessor cannot name it.
    private readonly FieldInfo _loading = typeof(DelveApp).GetField("_loading", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private readonly MobView[] _mobs = new MobView[256];

    public FrameState Read()
    {
        DelveGame? game = Game(app);
        WorldView? view = View(app);
        bool loading = _loading.GetValue(app) is not null;
        if (game is null || view is null)
        {
            return new FrameState(false, false, 0, 0, 0, 0, 0, 0, loading);
        }

        Double3 feet = game.Player.Feet;
        if (spawnMobs && !_spawned && view.IsComplete)
        {
            _spawned = true;
            Spawn(Mobs(game), feet);
        }

        if (!loading)
        {
            _soak?.Step(game, World(game), view.IsComplete);
        }

        return new FrameState(true, view.IsComplete, game.Columns.Radius, view.QueueLength, feet.X, feet.Z,
            StepsSinceSave(World(game)), game.CopyMobs(_mobs), loading);
    }

    private static void Spawn(MobSystem mobs, Double3 feet)
    {
        for (int i = 0; i < SpawnedMobs; i++)
        {
            double angle = i * Math.Tau / SpawnedMobs;
            double distance = 5 + (i % 4);
            var at = new Double3(feet.X + (Math.Cos(angle) * distance), feet.Y + 3, feet.Z + (Math.Sin(angle) * distance));
            mobs.SpawnAt(i % 2 == 0 ? MobKind.Grazer : MobKind.Hare, at);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_mobs")]
    private static extern ref MobSystem Mobs(DelveGame game);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_game")]
    private static extern ref DelveGame? Game(DelveApp app);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_view")]
    private static extern ref WorldView? View(DelveApp app);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_world")]
    private static extern ref GameWorld World(DelveGame game);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_stepsSinceSave")]
    private static extern ref long StepsSinceSave(GameWorld world);
}
#endif
