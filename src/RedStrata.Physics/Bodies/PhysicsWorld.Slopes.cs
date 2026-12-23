using System;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics.Bodies;

// Bodies on sloped land. They do not turn, so one rests on the point under its middle.
public sealed partial class PhysicsWorld
{
    /// <summary>A slow body that is this deep in the land rises. A deeper or faster one can have come in through a cliff and leaves by the nearest side.</summary>
    private const double MaxSunk = 1;

    /// <summary>
    /// Holds a body on the land and against walls. False, with nothing done, when no land slopes near it. The body moves straight up out of the
    /// land and only its velocity follows the normal, so that friction can hold it still.
    /// </summary>
    private bool ResolveSlope(int i, double dt)
    {
        if (!_collision.HasSlopes || Math.Max(_half[i].X, _half[i].Z) * 2 > Ground.MaxWidth) return false;
        Span<Ground.Slot> slots = stackalloc Ground.Slot[Ground.MaxTops];
        var land = new Ground(_collision, _scratchBoxes, slots);
        Aabb region = BodyBounds(i).Expand(VoxelMargin);
        if (!land.Gather(new Aabb(region.Min - new Double3(0, 2, 0), region.Max), _pos[i].Y - _half[i].Y)) return false;

        double way = _vel[i].Length * dt;
        double deepest = way < Math.Min(_half[i].X, _half[i].Z) * 0.5 ? MaxSunk : (way * 2) + VoxelMargin;
        for (int iter = 0; iter < VoxelIterations; iter++)
        {
            Double3 middle = _pos[i];
            bool held = false;
            if (land.Build(middle.X, middle.Z, out double height))
            {
                double depth = height - (middle.Y - _half[i].Y);
                held = depth <= deepest;
                if (held && depth > 0)
                {
                    _pos[i] = middle.WithY(height + _half[i].Y);
                    land.TryTop(MathX.FloorToInt(middle.X), MathX.FloorToInt(middle.Z), out GroundTop top);
                    Push(i, top.NormalAt(middle.X, middle.Z));
                }
            }

            foreach (Aabb box in land.Obstacles)
            {
                // The flat box of the column under the middle would take the speed down the slope away.
                if (held && box.Max.Y == height && middle.X >= box.Min.X && middle.X < box.Max.X && middle.Z >= box.Min.Z && middle.Z < box.Max.Z) continue;
                PushOut(i, in box);
            }
        }

        return true;
    }
}
