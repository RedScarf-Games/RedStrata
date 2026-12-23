using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;

namespace Delve.Game;

/// <summary>Behaviour states of one mob.</summary>
internal enum MobAiState : byte { Idle, Wander, Chase, Flee, Attack }

/// <summary>Mutable state of one mob slot. Lives in a fixed array owned by <see cref="MobSystem"/>.</summary>
internal struct MobState
{
    public int Id;
    public MobKind Kind;
    public int Health;
    public BodyState Body;
    public double KnockX;
    public double KnockZ;
    public double Yaw;
    public double WalkPhase;
    public double HurtFlash;
    public double StateTimer;
    public double AttackCooldown;
    public double AmbientTimer;
    public double FarTime;
    public double DirX;
    public double DirZ;
    public MobAiState State;
    public bool Dead;
    public bool PendingHurt;
    public byte Light;

    /// <summary>Feet position.</summary>
    public readonly Double3 Pos => Body.Feet;
}

/// <summary>Per-mob state machine: Idle, Wander, Chase, Flee, Attack. Static and allocation free.</summary>
internal static class MobAi
{
    public const double AttackRange = 1.4;
    public const double AttackInterval = 1.0;
    public const double FleeSeconds = 4.0;
    public const double AttackHold = 0.35;
    public const double KnockHorizontal = 0.6;
    public const double KnockUp = 0.35;
    private const double JumpSpeed = 8.5;
    private const double FluidSpeedFactor = 0.5;
    private const double TwoPi = 6.283185307179586;

    /// <summary>Updates the AI and moves the mob for one step.</summary>
    public static void Update(ref MobState m, MobDef def, IMobTerrain terrain, BodyMover mover, double dt, Double3 player, bool playerAlive,
        ref DelveRng rng, ref double damage, ref Double3 knockback)
    {
        m.HurtFlash = Math.Max(0.0, m.HurtFlash - dt * 3.0);
        m.AttackCooldown -= dt;
        m.StateTimer -= dt;

        double toX = player.X - m.Pos.X;
        double toZ = player.Z - m.Pos.Z;
        double distH = Math.Sqrt(toX * toX + toZ * toZ);
        double dyPlayer = player.Y - m.Pos.Y;

        if (def.Hostile)
        {
            UpdateHostile(ref m, def, terrain, player, playerAlive, ref rng, ref damage, ref knockback, toX, toZ, distH, dyPlayer);
        }
        else
        {
            UpdatePassive(ref m, ref rng, toX, toZ, distH);
        }

        double speed = def.Speed;
        double moveX = 0;
        double moveZ = 0;
        double mult = m.State switch
        {
            MobAiState.Wander => 0.5,
            MobAiState.Chase => 1.0,
            MobAiState.Flee => 1.3,
            _ => 0.0,
        };

        if (mult > 0.0)
        {
            double dirX = m.DirX;
            double dirZ = m.DirZ;
            if (m.State == MobAiState.Chase)
            {
                if (distH > 0.9)
                {
                    dirX = toX / distH;
                    dirZ = toZ / distH;
                }
                else
                {
                    mult = 0.0;
                }
            }
            if (mult > 0.0 && Blocked(ref m, def, terrain, dirX, dirZ))
            {
                if (m.State == MobAiState.Wander)
                {
                    PickDirection(ref m, ref rng);
                }
                mult = 0.0;
            }
            if (mult > 0.0)
            {
                moveX = dirX * speed * mult;
                moveZ = dirZ * speed * mult;
                m.Yaw = DetMath.Atan2(dirX, dirZ);
            }
        }

        double decay = Math.Max(0.0, 1.0 - 5.0 * dt);
        m.KnockX *= decay;
        m.KnockZ *= decay;
        double wade = m.Body.InFluid ? FluidSpeedFactor : 1.0;
        m.Body.Velocity = new Double3((moveX + m.KnockX) * wade, m.Body.Velocity.Y, (moveZ + m.KnockZ) * wade);

        mover.Step(ref m.Body, dt);
        if (m.Body.HitWall && m.Body.Grounded && (moveX != 0 || moveZ != 0))
        {
            m.Body.Velocity = m.Body.Velocity.WithY(JumpSpeed);
        }
        m.WalkPhase += Math.Sqrt(moveX * moveX + moveZ * moveZ) * dt * 2.0;
    }

    private static void UpdatePassive(ref MobState m, ref DelveRng rng, double toX, double toZ, double distH)
    {
        if (m.State == MobAiState.Flee)
        {
            if (m.StateTimer <= 0)
            {
                m.State = MobAiState.Idle;
                m.StateTimer = 1.0 + rng.Unit() * 2.0;
            }
            return;
        }
        if (m.StateTimer > 0)
        {
            return;
        }
        if (m.State == MobAiState.Idle)
        {
            m.State = MobAiState.Wander;
            m.StateTimer = 2.0 + rng.Unit() * 3.0;
            PickDirection(ref m, ref rng);
        }
        else
        {
            m.State = MobAiState.Idle;
            m.StateTimer = 1.0 + rng.Unit() * 3.0;
        }
    }

    private static void UpdateHostile(ref MobState m, MobDef def, IMobTerrain terrain, Double3 player, bool playerAlive,
        ref DelveRng rng, ref double damage, ref Double3 knockback, double toX, double toZ, double distH, double dyPlayer)
    {
        if (m.State == MobAiState.Flee)
        {
            if (m.StateTimer <= 0)
            {
                m.State = MobAiState.Idle;
            }
            return;
        }

        if (m.State == MobAiState.Attack)
        {
            if (m.StateTimer <= 0)
            {
                m.State = MobAiState.Chase;
            }
            return;
        }

        double dist3 = Math.Sqrt(distH * distH + dyPlayer * dyPlayer);
        bool chasing = m.State == MobAiState.Chase;
        bool canChase = playerAlive && (chasing ? dist3 <= def.SightRange * 1.5 : dist3 <= def.SightRange && HasLineOfSight(terrain, m.Pos, def.Height, player));
        if (!canChase)
        {
            if (chasing)
            {
                m.State = MobAiState.Wander;
                m.StateTimer = 2.0;
                PickDirection(ref m, ref rng);
            }
            else if (m.StateTimer <= 0)
            {
                if (m.State == MobAiState.Idle)
                {
                    m.State = MobAiState.Wander;
                    m.StateTimer = 2.0 + rng.Unit() * 3.0;
                    PickDirection(ref m, ref rng);
                }
                else
                {
                    m.State = MobAiState.Idle;
                    m.StateTimer = 1.0 + rng.Unit() * 3.0;
                }
            }
            return;
        }

        m.State = MobAiState.Chase;
        bool inReach = distH <= AttackRange && dyPlayer > -1.2 && dyPlayer < def.Height + 0.5;
        if (inReach && m.AttackCooldown <= 0)
        {
            damage += def.AttackDamage;
            double nx = distH > 1e-6 ? toX / distH : 0.0;
            double nz = distH > 1e-6 ? toZ / distH : 0.0;
            knockback = new Double3(nx * KnockHorizontal, KnockUp, nz * KnockHorizontal);
            m.AttackCooldown = AttackInterval;
            m.State = MobAiState.Attack;
            m.StateTimer = AttackHold;
        }
    }

    /// <summary>Samples the segment mob eye to player eye every half metre; true when no solid cell is hit.</summary>
    internal static bool HasLineOfSight(IMobTerrain terrain, Double3 mobFeet, double mobHeight, Double3 playerFeet)
    {
        double ex = mobFeet.X;
        double ey = mobFeet.Y + mobHeight * 0.8;
        double ez = mobFeet.Z;
        double dx = playerFeet.X - ex;
        double dy = playerFeet.Y + 1.6 - ey;
        double dz = playerFeet.Z - ez;
        double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        int steps = (int)(len / 0.5);
        for (int i = 1; i < steps; i++)
        {
            double t = i * 0.5 / len;
            if (terrain.IsSolid((int)Math.Floor(ex + dx * t), (int)Math.Floor(ey + dy * t), (int)Math.Floor(ez + dz * t)))
            {
                return false;
            }
        }
        return true;
    }

    private static void PickDirection(ref MobState m, ref DelveRng rng)
    {
        double a = rng.Unit() * TwoPi - Math.PI;
        m.DirX = DetMath.Cos(a);
        m.DirZ = DetMath.Sin(a);
    }

    /// <summary>True when the cell ahead holds lava (not for imps) or a drop of more than three blocks.</summary>
    private static bool Blocked(ref MobState m, MobDef def, IMobTerrain terrain, double dirX, double dirZ)
    {
        double ax = m.Pos.X + dirX * (def.HalfWidth + 0.6);
        double az = m.Pos.Z + dirZ * (def.HalfWidth + 0.6);
        int cx = (int)Math.Floor(ax);
        int cz = (int)Math.Floor(az);
        int fy = (int)Math.Floor(m.Pos.Y);
        if (def.Kind != MobKind.EmberImp && (terrain.IsLava(cx, fy, cz) || terrain.IsLava(cx, fy - 1, cz)))
        {
            return true;
        }
        if (m.Body.Grounded)
        {
            for (int d = 1; d <= 3; d++)
            {
                if (terrain.IsSolid(cx, fy - d, cz) || terrain.IsFluid(cx, fy - d, cz))
                {
                    return false;
                }
            }
            return true;
        }
        return false;
    }
}
