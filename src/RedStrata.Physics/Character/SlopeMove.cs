using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics.Character;

/// <summary>
/// <see cref="GroundMove"/> where the land slopes. The middle of the feet stays on the triangles, up and down, whatever the step height is; a
/// drop or a ledge between two columns, a block and an object are met as everywhere else.
/// </summary>
internal static class SlopeMove
{
    /// <summary>The way along the ground is done in parts of at most this length, so that a fast body does not cut through a hill.</summary>
    private const double Stride = 0.25;

    /// <summary>The land rises and falls less than this many metres per metre of way, in any direction.</summary>
    private const double Steepest = 2;

    private const double Epsilon = 1e-9;

    /// <summary>What <see cref="Stride"/> after stride changes.</summary>
    private ref struct State
    {
        public Ground Land;
        public Aabb Box;
        public Double3 Velocity;
        public double StepHeight, GroundSnap;
        public bool Follows, Grounded, HitX, HitY, HitZ;
    }

    /// <summary>
    /// Moves a body as <see cref="GroundMove.Move"/> does. False, with nothing done, when no land slopes near it and
    /// it is not inside of smooth land; the boxes are exact then.
    /// </summary>
    public static bool TryMove(in Aabb box, Double3 delta, Double3 v, double stepHeight, double groundSnap, bool follow,
        ICollisionSource collision, List<Aabb> scratch, out GroundMove.Result result)
    {
        result = default;
        if (!collision.HasSlopes || box.Max.X - box.Min.X > Ground.MaxWidth || box.Max.Z - box.Min.Z > Ground.MaxWidth) return false;
        if (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y) || !double.IsFinite(delta.Z)) return false; // the sweep reports it
        double dx = Math.Clamp(delta.X, -VoxelSweep.MaxDistance, VoxelSweep.MaxDistance);
        double dz = Math.Clamp(delta.Z, -VoxelSweep.MaxDistance, VoxelSweep.MaxDistance);
        int strides = (int)Math.Ceiling(Math.Sqrt((dx * dx) + (dz * dz)) / Stride);
        double partX = strides == 0 ? 0 : dx / strides, partZ = strides == 0 ? 0 : dz / strides;

        Span<Ground.Slot> slots = stackalloc Ground.Slot[Ground.MaxTops];
        var state = new State
        {
            Land = new Ground(collision, scratch, slots),
            Box = box,
            Velocity = v,
            StepHeight = stepHeight,
            GroundSnap = groundSnap,
            Follows = follow,
        };
        bool slopes = Gather(ref state, partX, delta.Y, partZ);
        if (!slopes && strides <= 1 && !(Build(ref state, in box, out double height) && height > box.Min.Y + Epsilon)) return false;

        double before = state.Box.Min.Y;
        MoveUpright(ref state, delta.Y);
        for (int i = 0; i < strides && (partX != 0 || partZ != 0); i++)
        {
            if (i > 0 || Math.Abs(state.Box.Min.Y - before) > Stride) Gather(ref state, partX, 0, partZ);
            if (Walk(ref state, partX, partZ)) continue;

            // Something above keeps the body from rising with the land. It may still slide along.
            if (partX != 0 && partZ != 0 && Walk(ref state, partX, 0))
            {
                partZ = 0;
                state.HitZ = true;
            }
            else if (partX != 0 && partZ != 0 && Walk(ref state, 0, partZ))
            {
                partX = 0;
                state.HitX = true;
            }
            else
            {
                state.HitX = partX != 0;
                state.HitZ = partZ != 0;
                break;
            }
        }

        v = state.Velocity;
        result = new GroundMove.Result
        {
            Box = state.Box,
            Velocity = new Double3(state.HitX ? 0 : v.X, v.Y, state.HitZ ? 0 : v.Z),
            Grounded = state.Grounded,
            HitWall = state.HitX || state.HitZ,
        };
        return true;
    }

    /// <summary>Reads the land around the box and the way to go, as far down as the body can follow it.</summary>
    private static bool Gather(ref State state, double dx, double dy, double dz)
    {
        Aabb way = state.Box.Sweep(new Double3(dx, dy, dz)).Expand(1e-6);
        double reach = Math.Max(state.GroundSnap, Stride * Steepest) + 1;
        double rise = Math.Max(state.StepHeight, Stride * Steepest) * 2;
        return state.Land.Gather(new Aabb(way.Min - new Double3(0, reach, 0), way.Max + new Double3(0, rise, 0)), state.Box.Min.Y);
    }

    private static bool Build(ref State state, in Aabb box, out double height) =>
        state.Land.Build((box.Min.X + box.Max.X) * 0.5, (box.Min.Z + box.Max.Z) * 0.5, out height);

    /// <summary>Gets the body out of the land it is in, then moves it up or down.</summary>
    private static void MoveUpright(ref State state, double dy)
    {
        if (Build(ref state, in state.Box, out double height) && height > state.Box.Min.Y + Epsilon)
        {
            // The land was raised, or somebody put the body here.
            SweepResult up = Sweep(in state, in state.Box, new Double3(0, height + VoxelSweep.Skin - state.Box.Min.Y, 0));
            if (up.HitY)
            {
                state.Grounded = true; // no room; it stays here and does not fall through the land
                state.Velocity = state.Velocity.WithY(0);
                return;
            }

            state.Box = state.Box.Offset(up.Moved);
        }

        if (dy == 0) return;
        SweepResult moved = Sweep(in state, in state.Box, new Double3(0, dy, 0));
        state.Box = state.Box.Offset(moved.Moved);
        if (!moved.HitY) return;
        state.HitY = true;
        state.Grounded = dy < 0;
        state.Velocity = state.Velocity.WithY(0);
    }

    /// <summary>One part of the way. False, with nothing changed, when the body has no room to rise with the land.</summary>
    private static bool Walk(ref State state, double dx, double dz)
    {
        Build(ref state, in state.Box, out _);
        Aabb start = state.Box;
        double way = Math.Sqrt((dx * dx) + (dz * dz));
        SweepResult direct = Sweep(in state, in start, new Double3(dx, 0, dz));
        if (state.StepHeight > 0 && direct.Blocked && StepUp(ref state, in start, dx, dz, way, in direct)) return true;

        Aabb end = start.Offset(direct.Moved);
        if (!Settle(ref state, ref end, way)) return false;
        state.Box = end;
        state.HitX = direct.HitX;
        state.HitZ = direct.HitZ;
        return true;
    }

    /// <summary>The way over a ledge, if it leads farther than the one that was blocked.</summary>
    private static bool StepUp(ref State state, in Aabb start, double dx, double dz, double way, in SweepResult direct)
    {
        SweepResult up = Sweep(in state, in start, new Double3(0, state.StepHeight, 0));
        Aabb raised = start.Offset(up.Moved);
        SweepResult forward = Sweep(in state, in raised, new Double3(dx, 0, dz));
        double directWay = (direct.Moved.X * direct.Moved.X) + (direct.Moved.Z * direct.Moved.Z);
        double raisedWay = (forward.Moved.X * forward.Moved.X) + (forward.Moved.Z * forward.Moved.Z);
        if (!(up.Moved.Y > 0) || Math.Sqrt(raisedWay) <= Math.Sqrt(directWay) + Epsilon) return false;

        Aabb end = raised.Offset(forward.Moved);
        if (Build(ref state, in end, out double height) && height > end.Min.Y)
        {
            if (!Rise(ref state, ref end, height, way)) end = start;
        }
        else
        {
            SweepResult down = Sweep(in state, in end, new Double3(0, -(up.Moved.Y + state.GroundSnap), 0));
            end = down.HitY ? end.Offset(down.Moved) : start;
        }

        if (end.Min == start.Min)
        {
            Build(ref state, in start, out _);
            return false;
        }

        Land(ref state);
        state.Box = end;
        state.HitX = forward.HitX;
        state.HitZ = forward.HitZ;
        return true;
    }

    /// <summary>Puts a body that has moved sideways on the land: up a slope, or down one if it walks.</summary>
    private static bool Settle(ref State state, ref Aabb box, double way)
    {
        bool stands = Build(ref state, in box, out double height);
        double feet = box.Min.Y;
        double target = stands ? height : double.NegativeInfinity;

        // A ledge beside the middle that holds the body and rises along the way, or begins there.
        double highest = feet + Math.Max(state.StepHeight, way * Steepest);
        foreach (Aabb o in state.Land.Obstacles)
        {
            if (o.Max.Y > Math.Max(feet, target) && o.Max.Y <= highest && o.Min.Y < feet
                && o.Min.X < box.Max.X - Epsilon && o.Max.X > box.Min.X + Epsilon && o.Min.Z < box.Max.Z - Epsilon && o.Max.Z > box.Min.Z + Epsilon)
            {
                target = o.Max.Y;
            }
        }

        if (target > feet + Epsilon)
        {
            if (!Rise(ref state, ref box, target, way)) return false;
            Land(ref state);
            return true;
        }

        if ((state.Grounded || state.Follows) && state.Velocity.Y <= 0)
        {
            double reach = state.GroundSnap;
            if (stands && feet - height <= (way * Steepest) + Epsilon) reach = Math.Max(reach, feet - height + (2 * VoxelSweep.Skin));
            SweepResult down = Sweep(in state, in box, new Double3(0, -reach, 0));
            if (down.HitY)
            {
                box = box.Offset(down.Moved);
                Land(ref state);
            }
        }

        return true;
    }

    /// <summary>Lifts a box to a height that a walk can reach. False when that is too high, a cliff, or something is in the way.</summary>
    private static bool Rise(ref State state, ref Aabb box, double height, double way)
    {
        double rise = height + VoxelSweep.Skin - box.Min.Y;
        if (rise > Math.Max(state.StepHeight, way * Steepest) + (4 * VoxelSweep.Skin)) return false;
        SweepResult up = Sweep(in state, in box, new Double3(0, rise, 0));
        if (up.HitY) return false;
        box = box.Offset(up.Moved);
        return true;
    }

    private static void Land(ref State state)
    {
        state.Grounded = true;
        state.Velocity = state.Velocity.WithY(0);
    }

    private static SweepResult Sweep(in State state, in Aabb box, Double3 delta) => VoxelSweep.MoveAmong(in box, delta, state.Land.Obstacles);
}
