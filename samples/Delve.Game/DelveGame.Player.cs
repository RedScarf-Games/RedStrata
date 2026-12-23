using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Physics.Character;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Game;

public sealed partial class DelveGame
{
    /// <summary>
    /// Moves the player to <paramref name="feet"/>, or out of the ground above it (loads the area, resets fall tracking and velocity).
    /// </summary>
    public void Teleport(Double3 feet)
    {
        ThrowIfDisposed();
        _player.Teleport(feet);
        LeaveGround();
        _vitals.HighestY = _player.Feet.Y;
        _vitals.WasOnGround = true;
    }

    /// <summary>
    /// Lifts the player out of solid cells. Older versions saved players and spawn points up to one metre inside the ground, and a player
    /// that starts there falls through it.
    /// </summary>
    private void LeaveGround()
    {
        var body = new BodyState { Feet = _player.Feet };
        _lift.Step(ref body, LiftSeconds);
        if (body.Feet.Y > _player.Feet.Y + 1e-6) _player.Teleport(body.Feet);
    }

    /// <summary>Restores fresh vitals at the spawn point and returns to Playing.</summary>
    public void Respawn()
    {
        ThrowIfDisposed();
        if (_phase != GamePhase.Dead) return;
        _vitals = PlayerVitals.Fresh();
        Teleport(_spawn);
        _phase = GamePhase.Playing;
        _hurtFlash = 0;
        Events.Push(new GameEvent(GameEventKind.Respawned, GameSound.None, _player.Feet, 0, 0, null));
    }

    /// <summary>Dismisses the win screen: the phase returns to Playing.</summary>
    public void ContinueAfterWin()
    {
        if (_phase == GamePhase.Won) _phase = GamePhase.Playing;
    }

    /// <summary>The fluid kind (Water, Lava) occupying a cell, or Air. Terrain pools and engine fluid cells both count.</summary>
    private BlockKind FluidKindAt(Int3 cell)
    {
        CellInfo c = World.Voxels.Cell(cell);
        if (!c.Material.IsAir)
        {
            BlockKind k = _materials.KindOf(c.Material);
            if (k == BlockKind.Water || k == BlockKind.Lava) return k;
        }
        if (!c.Fluid.IsAir)
        {
            return _materials.KindOf(c.Fluid) == BlockKind.Lava ? BlockKind.Lava : BlockKind.Water;
        }
        return BlockKind.Air;
    }

    private void MoveOnce(in PlayerInput input)
    {
        bool dives = input.Sneak && _player.InFluid; // the sneak key only slows down on land
        double speed = dives ? WalkSpeed : input.Sneak ? SneakSpeed : input.Sprint ? SprintSpeed : WalkSpeed;
        if (_inFluid) speed *= FluidSpeedFactor;
        double ahead = input.UsesStick ? input.MoveY : (input.Forward ? 1 : 0) - (input.Back ? 1 : 0);
        double side = input.UsesStick ? input.MoveX : (input.Right ? 1 : 0) - (input.Left ? 1 : 0);
        _player.Step(new MoveInput(ahead, side, _player.Yaw, input.Jump) { Down = dives }, speed, Step);
    }

    private void StepVitals(in PlayerInput input)
    {
        Double3 p = _player.Feet;
        BlockKind feetFluid = FluidKindAt(p.FloorToCell());
        BlockKind bodyFluid = FluidKindAt(new Double3(p.X, p.Y + 0.9, p.Z).FloorToCell());
        BlockKind headFluid = FluidKindAt(_player.Eye.FloorToCell());
        _inLava = feetFluid == BlockKind.Lava || bodyFluid == BlockKind.Lava;
        _headInWater = headFluid == BlockKind.Water;
        _inFluid = _player.InFluid || feetFluid != BlockKind.Air || bodyFluid != BlockKind.Air;
        bool moving = input.Forward || input.Back || input.Left || input.Right || input.UsesStick;
        var env = new VitalsInput(p.Y, _player.OnGround, _inFluid, _headInWater, _inLava,
            input.Sprint && moving && !input.Sneak, moving);
        SurvivalRules.Step(ref _vitals, env, Step, out double damage);
        if (damage > 0) DamagePlayer(damage, default);
    }

    private void DamagePlayer(double amount, Double3 knockback)
    {
        if (_phase == GamePhase.Dead || amount <= 0) return;
        if (knockback != default) _player.Velocity += knockback;
        bool died = SurvivalRules.ApplyDamage(ref _vitals, amount);
        _hurtFlash = 1.0;
        Events.Push(new GameEvent(GameEventKind.PlayerHurt, GameSound.Hurt, _player.Feet, (int)amount, 0, null));
        if (died) Die();
    }

    private void Die()
    {
        _vitals.Health = 0;
        _phase = GamePhase.Dead;
        CloseStation();
        Double3 at = new(_player.Feet.X, _player.Feet.Y + 0.5, _player.Feet.Z);
        for (int i = 0; i < Inventory.Size; i++)
        {
            ItemStack s = Inventory[i];
            if (s.IsEmpty) continue;
            SpawnDrop(s, at, ScatterVelocity(i), true);
            Inventory.Set(i, default);
        }
        Events.Push(new GameEvent(GameEventKind.PlayerDied, GameSound.Death, _player.Feet, 0, 0, null));
    }

    private static Double3 ScatterVelocity(int i)
    {
        double a = i * 0.7;
        return new Double3(DetMath.Cos(a) * 2.0, 3.0, DetMath.Sin(a) * 2.0);
    }
}
