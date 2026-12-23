using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Collision;

namespace RedStrata.Physics.Character;

/// <summary>
/// Deterministic, allocation-free character controller. Doubles only, caller-owned scratch list.
/// Walking uses gravity, axis-separated sweeps, step-up (<see cref="CharacterSettings.StepHeight"/>),
/// and ground snap. Swimming damps velocity toward input with no gravity.
/// </summary>
public sealed class CharacterController
{
    private readonly CharacterSettings _s;

    public CharacterController(CharacterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        _s = settings;
    }

    public CharacterSettings Settings => _s;

    /// <summary>Advances <paramref name="state"/> by <paramref name="dt"/> seconds.</summary>
    public void Step(ref CharacterState state, in CharacterInput input, double dt,
        ICollisionSource collision, IFluidSource? fluid, List<Aabb> scratch)
    {
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentNullException.ThrowIfNull(scratch);
        if (!(dt > 0) || !double.IsFinite(dt)) return;

        Double3 move = ClampUnit(input.Move);
        Double3 center = state.Position + new Double3(0, _s.Height * 0.5, 0);
        state.InFluid = fluid is not null && state.Mode == CharacterMode.Walking && fluid.Sample(center, out _);

        switch (state.Mode)
        {
            case CharacterMode.Noclip:
                state.Velocity = move * _s.FlySpeed;
                state.Position = state.Position + state.Velocity * dt;
                state.OnGround = false;
                state.InFluid = false;
                return;

            case CharacterMode.Flying:
                state.Velocity = move * _s.FlySpeed;
                state.OnGround = false;
                state.InFluid = false;
                MoveBlocked(ref state, state.Velocity * dt, collision, scratch);
                return;

            default:
                StepWalking(ref state, input, move, dt, collision, scratch);
                return;
        }
    }

    private void StepWalking(ref CharacterState state, in CharacterInput input, Double3 move, double dt,
        ICollisionSource collision, List<Aabb> scratch)
    {
        bool wasGrounded = state.OnGround;
        Double3 v = state.Velocity;

        if (state.InFluid)
        {
            Double3 target = move * _s.SwimSpeed;
            double k = Math.Min(1.0, _s.SwimDamping * dt);
            v = v + (target - v) * k;
            state.OnGround = false;
            state.Velocity = v;
            MoveBlocked(ref state, v * dt, collision, scratch);
            return;
        }

        bool jumped = wasGrounded && input.Jump;
        double startY = jumped ? _s.JumpSpeed : v.Y;
        v = new Double3(move.X * _s.WalkSpeed, startY - _s.Gravity * dt, move.Z * _s.WalkSpeed);

        // Gravity is constant, so the mean of both speeds gives the exact height at any step rate.
        Double3 delta = new(v.X * dt, (startY + v.Y) * 0.5 * dt, v.Z * dt);
        Aabb box = Box(state.Position, _s);
        GroundMove.Result moved = GroundMove.Move(in box, delta, v, _s.StepHeight, _s.GroundSnap, wasGrounded && !jumped,
            collision, scratch);
        state.Position = GroundMove.FeetOf(in moved.Box);
        state.Velocity = moved.Velocity;
        state.OnGround = moved.Grounded;
    }

    private void MoveBlocked(ref CharacterState state, Double3 delta, ICollisionSource collision, List<Aabb> scratch)
    {
        Aabb box = Box(state.Position, _s);
        if (SlopeMove.TryMove(in box, delta, state.Velocity, 0, 0, false, collision, scratch, out GroundMove.Result moved))
        {
            state.Position = GroundMove.FeetOf(in moved.Box);
            state.Velocity = moved.Velocity;
            return;
        }

        SweepResult r = VoxelSweep.Move(box, delta, collision, scratch);
        state.Position = state.Position + r.Moved;
        Double3 v = state.Velocity;
        state.Velocity = new Double3(r.HitX ? 0 : v.X, r.HitY ? 0 : v.Y, r.HitZ ? 0 : v.Z);
    }

    private static Aabb Box(Double3 feet, CharacterSettings s) => Aabb.FromFeet(feet, s.Width, s.Height);

    private static Double3 ClampUnit(Double3 v)
    {
        double len = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        if (!double.IsFinite(len)) return default;
        if (len <= 1.0) return v;
        return v / len;
    }
}
