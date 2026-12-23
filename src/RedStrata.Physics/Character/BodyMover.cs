using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics.Character;

/// <summary>Position and motion of one body. Rules write <see cref="Velocity"/>; the mover writes the rest.</summary>
public struct BodyState
{
    /// <summary>Bottom centre of the body.</summary>
    public Double3 Feet;

    /// <summary>Velocity in m/s. Set Y above 0 while <see cref="Grounded"/> to jump.</summary>
    public Double3 Velocity;

    /// <summary>Standing on something after the last step.</summary>
    public bool Grounded;

    /// <summary>The last step ran into something sideways that was too high to step onto.</summary>
    public bool HitWall;

    /// <summary>The middle of the body was in a fluid during the last step.</summary>
    public bool InFluid;
}

/// <summary>
/// Moves bodies that own their velocity, such as mobs, dropped items and projectiles: gravity, fluids, collision, step-up and
/// friction. One mover serves every body of its kind. Deterministic, without allocations, and equal at any step rate as long
/// as nothing is hit. Not thread-safe. A player walks with <see cref="CharacterController"/>; bodies that push each other
/// belong to <see cref="Bodies.PhysicsWorld"/>.
/// </summary>
public sealed class BodyMover
{
    /// <summary>Largest speed along one axis. Bounds the distance one step has to sweep.</summary>
    public const double TopSpeed = 200;

    private const double MaxCoordinate = 1e8;
    private const double MaxStepSeconds = 1;

    /// <summary>How far a body rises at once to get out of solid cells.</summary>
    private const double MaxLift = 8;

    /// <summary>Overlap up to these sizes is contact. Below the feet it is that of the sweep, which ignores deeper boxes.</summary>
    private const double FeetTouch = 1e-9;
    private const double SideTouch = 1e-6;

    private readonly BodySettings _s;
    private readonly ICollisionSource _collision;
    private readonly IFluidSource? _fluid;
    private readonly List<Aabb> _scratch = new();

    /// <summary>Creates a mover for one kind of body.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A setting is out of range.</exception>
    public BodyMover(BodySettings settings, ICollisionSource collision, IFluidSource? fluid = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(collision);
        settings.Validate();
        _s = settings;
        _collision = collision;
        _fluid = fluid;
    }

    /// <summary>
    /// Moves the body by one step. A body inside solid cells first rises to the nearest free place, at most 8 m; without one,
    /// or with a position that is not finite, it holds still and keeps its state.
    /// </summary>
    /// <param name="body">Body to move. Its velocity is limited to <see cref="TopSpeed"/> per axis.</param>
    /// <param name="dt">Seconds per step, 0 to 1.</param>
    public void Step(ref BodyState body, double dt)
    {
        if (!(dt >= 0 && dt <= MaxStepSeconds)) throw new ArgumentOutOfRangeException(nameof(dt), "A step lasts 0 to 1 second.");
        if (dt == 0 || !IsPosition(body.Feet)) return;

        Double3 feet = body.Feet;
        if (!TryLift(ref feet)) return;

        bool lifted = feet.Y != body.Feet.Y;
        var v = new Double3(Limit(body.Velocity.X), lifted ? 0 : Limit(body.Velocity.Y), Limit(body.Velocity.Z));
        bool jumps = v.Y > 0;
        bool inFluid = _fluid is not null && _fluid.Sample(feet + new Double3(0, _s.Height * 0.5, 0), out _);
        double friction = inFluid ? _s.FluidDrag : body.Grounded && !jumps ? _s.GroundFriction : 0;
        double endX = Slow(v.X, 0, friction, dt, out double dx);
        double endZ = Slow(v.Z, 0, friction, dt, out double dz);
        double endY = inFluid ? Slow(v.Y, _s.FloatSpeed, friction, dt, out double dy) : Fall(v.Y, dt, out dy);

        Aabb box = Aabb.FromFeet(feet, _s.HalfWidth * 2, _s.Height);
        bool follows = body.Grounded && !jumps && !inFluid;
        GroundMove.Result moved = GroundMove.Move(in box, new Double3(dx, dy, dz), new Double3(endX, endY, endZ),
            _s.StepHeight, _s.StepHeight, follows, _collision, _scratch);

        body.Feet = GroundMove.FeetOf(in moved.Box);
        body.Velocity = moved.Velocity;
        body.Grounded = moved.Grounded;
        body.HitWall = moved.HitWall;
        body.InFluid = inFluid;
    }

    /// <summary>Speed after pulling it towards <paramref name="target"/> with <paramref name="rate"/> per second, and the exact way covered.</summary>
    private static double Slow(double speed, double target, double rate, double dt, out double way)
    {
        double k = rate * dt;
        if (k < 1e-9) // the formula below would divide a rounding error by the rate
        {
            way = speed * dt;
            return speed;
        }

        double left = DetMath.Exp(-k);
        way = target * dt + (speed - target) * (1 - left) / rate;
        return target + (speed - target) * left;
    }

    /// <summary>Speed after falling with a limited speed, and the exact way covered.</summary>
    private double Fall(double speed, double dt, out double way)
    {
        speed = Math.Max(speed, -_s.MaxFallSpeed);
        double end = speed - _s.Gravity * dt;
        if (end >= -_s.MaxFallSpeed)
        {
            way = (speed + end) * 0.5 * dt;
            return end;
        }

        double accelerating = (speed + _s.MaxFallSpeed) / _s.Gravity;
        way = (speed - _s.MaxFallSpeed) * 0.5 * accelerating - _s.MaxFallSpeed * (dt - accelerating);
        return -_s.MaxFallSpeed;
    }

    /// <summary>Raises the feet out of solid cells. False when there is no free place within reach.</summary>
    private bool TryLift(ref Double3 feet)
    {
        double half = _s.HalfWidth;
        double top = feet.Y + MaxLift;
        if (_collision.HasSlopes && half * 2 <= Ground.MaxWidth && TryLiftFromSlope(ref feet, out bool free)) return free;
        _scratch.Clear();
        _collision.CollectBoxes(new Aabb(new Double3(feet.X - half, feet.Y, feet.Z - half),
            new Double3(feet.X + half, feet.Y + _s.Height, feet.Z + half)), _scratch);
        double y = Above(feet, feet.Y, CollectionsMarshal.AsSpan(_scratch));
        if (y == feet.Y) return true;

        _scratch.Clear();
        _collision.CollectBoxes(new Aabb(new Double3(feet.X - half, feet.Y, feet.Z - half),
            new Double3(feet.X + half, top + _s.Height, feet.Z + half)), _scratch);
        return TryRise(ref feet, y, top, CollectionsMarshal.AsSpan(_scratch));
    }

    /// <summary>The same where the land slopes. False when it does not near the body.</summary>
    private bool TryLiftFromSlope(ref Double3 feet, out bool free)
    {
        free = true;
        Span<Ground.Slot> slots = stackalloc Ground.Slot[Ground.MaxTops];
        var land = new Ground(_collision, _scratch, slots);
        var region = new Aabb(new Double3(feet.X - _s.HalfWidth, feet.Y - 2, feet.Z - _s.HalfWidth),
            new Double3(feet.X + _s.HalfWidth, feet.Y + MaxLift + _s.Height, feet.Z + _s.HalfWidth));
        if (!land.Gather(in region, feet.Y)) return false;

        // The land under the middle, blocks and objects. The side of a cliff that begins beside the body does not lift it to the top.
        land.Build(feet.X, feet.Z, out _, ledges: false);
        double y = Above(feet, feet.Y, land.Obstacles);
        if (y != feet.Y) free = TryRise(ref feet, y, feet.Y + MaxLift, land.Obstacles);
        return true;
    }

    private bool TryRise(ref Double3 feet, double y, double top, ReadOnlySpan<Aabb> boxes)
    {
        while (y <= top)
        {
            double next = Above(feet, y, boxes);
            if (next == y)
            {
                feet = feet.WithY(y);
                return true;
            }

            y = next; // rises to the top of a box each time
        }

        return false;
    }

    /// <summary>Top of the highest collected box that a body with its feet at <paramref name="y"/> overlaps, or y itself.</summary>
    private double Above(Double3 feet, double y, ReadOnlySpan<Aabb> boxes)
    {
        double half = _s.HalfWidth - SideTouch;
        double head = y + _s.Height - SideTouch;
        double highest = y;
        foreach (Aabb box in boxes)
        {
            if (box.Min.X < feet.X + half && box.Max.X > feet.X - half && box.Min.Z < feet.Z + half && box.Max.Z > feet.Z - half
                && box.Min.Y < head && box.Max.Y > y + FeetTouch)
            {
                highest = Math.Max(highest, box.Max.Y);
            }
        }

        return highest;
    }

    private static bool IsPosition(Double3 p) =>
        Math.Abs(p.X) <= MaxCoordinate && Math.Abs(p.Y) <= MaxCoordinate && Math.Abs(p.Z) <= MaxCoordinate;

    private static double Limit(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, -TopSpeed, TopSpeed);
}
