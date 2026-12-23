#if RS_MEASURE
using System.Runtime.CompilerServices;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform.Android;
using RedStrata.View;

namespace HelloVoxel.Android;

/// <summary>Reads what the frame probe asks for. The sample keeps it private, so a measurement build looks in; nothing is changed.</summary>
internal static class FrameStateOfHello
{
    public static FrameState Read(HelloGame game)
    {
        GameWorld world = World(game);
        WorldView view = View(game);
        if (world is null || view is null || Walker(game) is not { } player)
        {
            return default;
        }

        Double3 feet = player.Feet;
        return new FrameState(true, view.IsComplete, world.Columns.Radius, view.QueueLength, feet.X, feet.Z, StepsSinceSave(world), 0);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_world")]
    private static extern ref GameWorld World(HelloGame game);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_view")]
    private static extern ref WorldView View(HelloGame game);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_player")]
    private static extern ref Player Walker(HelloGame game);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_stepsSinceSave")]
    private static extern ref long StepsSinceSave(GameWorld world);
}
#endif
