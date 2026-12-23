using System;
using RedStrata.Core.Mathematics;

namespace Delve.Game;

public sealed partial class DelveGame
{
    private DropSystem _drops = null!;
    private MobSystem _mobs = null!;
    private HostedMobTerrain _mobTerrain = null!;

    /// <summary>Copies render views of the live mobs; returns the number written.</summary>
    public int CopyMobs(Span<MobView> output) => _mobs.CopyViews(output);

    /// <summary>Copies render views of the dropped items; returns the number written.</summary>
    public int CopyDrops(Span<DropView> output) => _drops.CopyViews(output);

    private void InitMobs()
    {
        _drops = new DropSystem();
        _mobs = new MobSystem(Content, _seed);
        _mobTerrain = new HostedMobTerrain(_world);
    }

    private void StepMobs()
    {
        _mobs.Step(_mobTerrain, Clock.Daylight, Step, _player.Feet, _phase != GamePhase.Dead, Events, _drops,
            out double damage, out Double3 knockback);
        if (damage > 0) DamagePlayer(damage, knockback);
    }

    private void StepDrops() =>
        _drops.Step(_mobTerrain, Step, _phase == GamePhase.Dead ? new Double3(0, -1e9, 0) : _player.Feet, Inventory, Events);

    private void SpawnDrop(ItemStack stack, Double3 pos, Double3 vel, bool playerOwned = false) => _drops.Spawn(stack, pos, vel, playerOwned);

    private bool TryHitMob(Double3 eye, Double3 dir, double reach, int damage, double knockback) =>
        _mobs.TryHit(eye, dir, reach, damage, knockback, out _);
}
