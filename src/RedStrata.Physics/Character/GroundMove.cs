using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics.Character;

/// <summary>
/// One step of a body that walks and falls: sweep, step-up onto a ledge and ground snap. Shared by
/// <see cref="CharacterController"/> and <see cref="BodyMover"/>.
/// </summary>
internal static class GroundMove
{
    private const double Epsilon = 1e-9;

    internal struct Result
    {
        public Aabb Box;
        public Double3 Velocity;
        public bool Grounded;
        public bool HitWall;
    }

    /// <summary>Moves <paramref name="box"/> by <paramref name="delta"/>.</summary>
    /// <param name="box">Box at the start of the step.</param>
    /// <param name="delta">Wanted displacement.</param>
    /// <param name="v">Velocity at the end of the step. The parts that ran into something come back as 0.</param>
    /// <param name="stepHeight">Highest ledge climbed without a jump.</param>
    /// <param name="groundSnap">Largest drop that is followed without falling.</param>
    /// <param name="follow">True when the body stood on the ground and did not jump, so that it follows a drop.</param>
    /// <param name="collision">World collision.</param>
    /// <param name="scratch">Reused list.</param>
    public static Result Move(in Aabb box, Double3 delta, Double3 v, double stepHeight, double groundSnap, bool follow,
        ICollisionSource collision, List<Aabb> scratch)
    {
        if (SlopeMove.TryMove(in box, delta, v, stepHeight, groundSnap, follow, collision, scratch, out Result onSlope)) return onSlope;
        SweepResult r = VoxelSweep.Move(box, delta, collision, scratch);
        Aabb end = box.Offset(r.Moved);
        bool hitX = r.HitX, hitY = r.HitY, hitZ = r.HitZ;
        bool grounded = r.HitY && delta.Y < 0;
        bool stepped = false;

        if (stepHeight > 0 && (r.HitX || r.HitZ) && (delta.X != 0 || delta.Z != 0))
        {
            SweepResult up = VoxelSweep.Move(box, new Double3(0, stepHeight, 0), collision, scratch);
            Aabb raised = box.Offset(up.Moved);
            SweepResult fwd = VoxelSweep.Move(raised, new Double3(delta.X, 0, delta.Z), collision, scratch);
            Aabb forward = raised.Offset(fwd.Moved);
            SweepResult down = VoxelSweep.Move(forward,
                new Double3(0, -(up.Moved.Y + groundSnap), 0), collision, scratch);

            double directXZ = Math.Sqrt(r.Moved.X * r.Moved.X + r.Moved.Z * r.Moved.Z);
            double stepXZ = Math.Sqrt(fwd.Moved.X * fwd.Moved.X + fwd.Moved.Z * fwd.Moved.Z);
            if (down.HitY && stepXZ > directXZ + Epsilon && up.Moved.Y > 0)
            {
                end = forward.Offset(down.Moved);
                hitX = fwd.HitX;
                hitZ = fwd.HitZ;
                hitY = true;
                grounded = true;
                stepped = true;
                v = new Double3(v.X, 0, v.Z);
            }
        }

        if (hitY && !stepped && delta.Y > 0) v = new Double3(v.X, 0, v.Z);   // ceiling
        if (grounded && !stepped) v = new Double3(v.X, 0, v.Z);
        if (hitX) v = new Double3(0, v.Y, v.Z);
        if (hitZ) v = new Double3(v.X, v.Y, 0);

        if (!grounded && follow && v.Y <= 0)
        {
            SweepResult snap = VoxelSweep.Move(end, new Double3(0, -groundSnap, 0), collision, scratch);
            if (snap.HitY)
            {
                end = end.Offset(snap.Moved);
                grounded = true;
                v = new Double3(v.X, 0, v.Z);
            }
        }

        return new Result { Box = end, Velocity = v, Grounded = grounded, HitWall = hitX || hitZ };
    }

    /// <summary>Bottom centre of a box.</summary>
    public static Double3 FeetOf(in Aabb box) =>
        new((box.Min.X + box.Max.X) * 0.5, box.Min.Y, (box.Min.Z + box.Max.Z) * 0.5);
}
