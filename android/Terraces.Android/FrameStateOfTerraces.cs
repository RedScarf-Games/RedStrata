#if RS_MEASURE
using System.Runtime.CompilerServices;
using RedStrata.App;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Platform.Android;
using RedStrata.View;

namespace Terraces.Android;

/// <summary>Reads what the frame probe asks for. The engine keeps the steps since the last save private, so a measurement build looks in.</summary>
internal static class FrameStateOfTerraces
{
    public static FrameState Read(TerracesApp game)
    {
        GameWorld world = game.World;
        WorldView view = game.View;
        if (world is null || view is null)
        {
            return default;
        }

        Double3 focus = game.Camera.Focus;
        return new FrameState(true, view.IsComplete, world.Columns.Radius, view.QueueLength, focus.X, focus.Z, StepsSinceSave(world), 0);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_stepsSinceSave")]
    private static extern ref long StepsSinceSave(GameWorld world);
}
#endif
