using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;

namespace Delve.Game;

/// <summary>Spawning, AI, physics, damage and drops for all mobs. Fixed pool, deterministic from the seed. Single owner thread.</summary>
public sealed class MobSystem
{
    /// <summary>Seconds between spawn attempts.</summary>
    public const double SpawnInterval = 0.5;

    /// <summary>Hostile mob cap.</summary>
    public const int MaxHostile = 24;

    /// <summary>Passive mob cap.</summary>
    public const int MaxPassive = 10;

    /// <summary>Spawn ring, horizontal metres from the player.</summary>
    public const double SpawnMinDistance = 16.0;

    /// <summary>Spawn ring outer radius.</summary>
    public const double SpawnMaxDistance = 40.0;

    /// <summary>Mobs farther than this are removed.</summary>
    public const double DespawnDistance = 96.0;

    /// <summary>Hostile mobs beyond <see cref="FarDistance"/> for this long are removed.</summary>
    public const double FarDespawnSeconds = 120.0;

    /// <summary>Distance counted as far for the hostile timeout.</summary>
    public const double FarDistance = 48.0;

    /// <summary>Largest light level (after daylight scaling) a hostile mob spawns in.</summary>
    public const int MaxSpawnLight = 3;

    private readonly DelveContent _content;
    private readonly ulong _seed;
    private readonly MobState[] _mobs;
    private int _count;
    private int _nextId = 1;
    private long _tick;
    private double _spawnTimer;
    private readonly BodyMover[] _movers = new BodyMover[(int)MobKind.Count];
    private IMobTerrain? _terrain;

    /// <summary>Creates a mob system with a pool of <paramref name="maxMobs"/>.</summary>
    public MobSystem(DelveContent content, ulong seed, int maxMobs = 64)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMobs, 1);
        _content = content;
        _seed = seed;
        _mobs = new MobState[maxMobs];
    }

    /// <summary>Content tables this system was built with.</summary>
    public DelveContent Content => _content;

    /// <summary>Number of live mobs (including ones that died this tick and are not yet removed).</summary>
    public int Count => _count;

    /// <summary>Number of live mobs of the given kind.</summary>
    public int CountOf(MobKind kind)
    {
        int n = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_mobs[i].Kind == kind && !_mobs[i].Dead)
            {
                n++;
            }
        }
        return n;
    }

    /// <summary>Steps all mobs. <paramref name="daylight"/> is in [0, 1].</summary>
    public void Step(IMobTerrain terrain, double daylight, double dt, Double3 playerFeet, bool playerAlive, GameEventQueue ev,
        DropSystem drops, out double damageToPlayer, out Double3 knockback)
    {
        damageToPlayer = 0;
        knockback = default;
        _tick++;
        if (!ReferenceEquals(_terrain, terrain))
        {
            _terrain = terrain;
            for (int k = 0; k < _movers.Length; k++)
            {
                _movers[k] = terrain.CreateMover(DelveMobs.BodyOf(DelveMobs.Get((MobKind)k)));
            }
        }

        ResolveDeaths(ev, drops);

        _spawnTimer += dt;
        if (_spawnTimer >= SpawnInterval)
        {
            _spawnTimer -= SpawnInterval;
            if (_spawnTimer > SpawnInterval)
            {
                _spawnTimer = 0;
            }
            DelveRng spawnRng = DelveRng.For(_seed, _tick, 0);
            TrySpawn(terrain, daylight, playerFeet, ref spawnRng, true);
            TrySpawn(terrain, daylight, playerFeet, ref spawnRng, false);
        }

        for (int i = 0; i < _count; i++)
        {
            ref MobState m = ref _mobs[i];
            MobDef def = DelveMobs.Get(m.Kind);
            DelveRng rng = DelveRng.For(_seed, _tick, m.Id);

            double distH = Math.Sqrt((m.Pos.X - playerFeet.X) * (m.Pos.X - playerFeet.X) + (m.Pos.Z - playerFeet.Z) * (m.Pos.Z - playerFeet.Z));
            double dist3 = (m.Pos - playerFeet).Length;
            if (dist3 > DespawnDistance)
            {
                Remove(i--);
                continue;
            }
            if (def.Hostile)
            {
                m.FarTime = distH > FarDistance ? m.FarTime + dt : 0.0;
                if (m.FarTime >= FarDespawnSeconds)
                {
                    Remove(i--);
                    continue;
                }
            }

            MobAi.Update(ref m, def, terrain, _movers[(int)m.Kind], dt, playerFeet, playerAlive, ref rng, ref damageToPlayer, ref knockback);

            m.AmbientTimer -= dt;
            if (m.AmbientTimer <= 0)
            {
                m.AmbientTimer = 6.0 + rng.Unit() * 6.0;
                if (dist3 <= SpawnMaxDistance + 8.0 && def.Ambient != GameSound.None)
                {
                    ev.Push(new GameEvent(GameEventKind.Sound, def.Ambient, m.Pos, 0, 0, null));
                }
            }

            if (terrain.TryGetLight((int)Math.Floor(m.Pos.X), (int)Math.Floor(m.Pos.Y + def.Height * 0.9), (int)Math.Floor(m.Pos.Z), out int sky, out int block))
            {
                m.Light = (byte)(sky | (block << 4));
            }
        }
    }

    private void ResolveDeaths(GameEventQueue ev, DropSystem drops)
    {
        for (int i = 0; i < _count; i++)
        {
            ref MobState m = ref _mobs[i];
            if (m.Dead)
            {
                MobDef def = DelveMobs.Get(m.Kind);
                ev.Push(new GameEvent(GameEventKind.Sound, GameSound.MobDeath, m.Pos, 0, 0, null));
                DelveRng rng = DelveRng.For(_seed, _tick, m.Id);
                if (!def.Drop.IsNone && def.DropMax > 0)
                {
                    int n = def.DropMin + rng.Below(def.DropMax - def.DropMin + 1);
                    if (n > 0)
                    {
                        var vel = new Double3((rng.Unit() - 0.5) * 2.0, 3.0, (rng.Unit() - 0.5) * 2.0);
                        drops.Spawn(new ItemStack(def.Drop, n, -1), m.Pos + new Double3(0, 0.4, 0), vel);
                    }
                }
                Remove(i--);
            }
            else if (m.PendingHurt)
            {
                m.PendingHurt = false;
                ev.Push(new GameEvent(GameEventKind.Sound, GameSound.MobHurt, m.Pos, 0, 0, null));
            }
        }
    }

    private void TrySpawn(IMobTerrain t, double daylight, Double3 player, ref DelveRng rng, bool hostile)
    {
        if (_count >= _mobs.Length)
        {
            return;
        }
        int hostileCount = 0;
        int passiveCount = 0;
        for (int i = 0; i < _count; i++)
        {
            if (DelveMobs.Get(_mobs[i].Kind).Hostile)
            {
                hostileCount++;
            }
            else
            {
                passiveCount++;
            }
        }

        double angle = rng.Unit() * 6.283185307179586 - Math.PI;
        double dist = SpawnMinDistance + rng.Unit() * (SpawnMaxDistance - SpawnMinDistance);
        int cx = (int)Math.Floor(player.X + DetMath.Cos(angle) * dist);
        int cz = (int)Math.Floor(player.Z + DetMath.Sin(angle) * dist);

        if (hostile)
        {
            if (hostileCount >= MaxHostile)
            {
                return;
            }
            int y0 = (int)Math.Floor(player.Y) + rng.Below(33) - 16;
            int y = int.MinValue;
            for (int cy = y0; cy > y0 - 12; cy--)
            {
                if (t.IsSolid(cx, cy - 1, cz) && !t.IsSolid(cx, cy, cz) && !t.IsSolid(cx, cy + 1, cz) && !t.IsFluid(cx, cy, cz))
                {
                    y = cy;
                    break;
                }
            }
            if (y == int.MinValue)
            {
                return;
            }
            if (!t.TryGetLight(cx, y, cz, out int sky, out int block) || block > MaxSpawnLight || sky * daylight > MaxSpawnLight)
            {
                return;
            }
            int fit = 0;
            for (int k = (int)MobKind.Crawler; k < (int)MobKind.Count; k++)
            {
                MobDef d = DelveMobs.Get((MobKind)k);
                if (d.Hostile && y >= d.MinDepthY && y <= d.MaxDepthY)
                {
                    fit++;
                }
            }
            if (fit == 0)
            {
                return;
            }
            int pick = rng.Below(fit);
            for (int k = (int)MobKind.Crawler; k < (int)MobKind.Count; k++)
            {
                MobDef d = DelveMobs.Get((MobKind)k);
                if (d.Hostile && y >= d.MinDepthY && y <= d.MaxDepthY && pick-- == 0)
                {
                    Add((MobKind)k, cx, y, cz, ref rng);
                    return;
                }
            }
        }
        else
        {
            if (passiveCount >= MaxPassive || daylight < 0.5)
            {
                return;
            }
            int sy = t.SurfaceY(cx, cz);
            if (sy == int.MinValue || !t.IsGrass(cx, sy - 1, cz) || t.IsSolid(cx, sy, cz) || t.IsSolid(cx, sy + 1, cz) || t.IsFluid(cx, sy, cz))
            {
                return;
            }
            if (!t.TryGetLight(cx, sy, cz, out int sky, out _) || sky < 12)
            {
                return;
            }
            Add(rng.Below(2) == 0 ? MobKind.Hare : MobKind.Grazer, cx, sy, cz, ref rng);
        }
    }

    private void Add(MobKind kind, int cx, int y, int cz, ref DelveRng rng)
    {
        MobDef def = DelveMobs.Get(kind);
        _mobs[_count++] = new MobState
        {
            Id = _nextId++,
            Kind = kind,
            Health = def.MaxHealth,
            Body = new BodyState { Feet = new Double3(cx + 0.5, y, cz + 0.5) },
            State = MobAiState.Idle,
            StateTimer = rng.Unit() * 2.0,
            AmbientTimer = 6.0 + rng.Unit() * 6.0,
            Yaw = rng.Unit() * 6.283185307179586 - Math.PI,
            Light = 0xF0,
        };
    }

    /// <summary>
    /// Adds a mob at a position (used by tests and commands). Returns false when the pool is full.
    /// </summary>
    public bool SpawnAt(MobKind kind, Double3 feet)
    {
        if (_count >= _mobs.Length)
        {
            return false;
        }
        MobDef def = DelveMobs.Get(kind);
        _mobs[_count++] = new MobState
        {
            Id = _nextId++,
            Kind = kind,
            Health = def.MaxHealth,
            Body = new BodyState { Feet = feet },
            State = MobAiState.Idle,
            StateTimer = 1.0,
            AmbientTimer = 8.0,
            Light = 0xF0,
        };
        return true;
    }

    /// <summary>True when the unit cell at <paramref name="cell"/> overlaps any living mob's box.</summary>
    public bool OverlapsCell(Int3 cell)
    {
        for (int i = 0; i < _count; i++)
        {
            ref MobState m = ref _mobs[i];
            if (m.Dead)
            {
                continue;
            }
            MobDef def = DelveMobs.Get(m.Kind);
            if (cell.X + 1 > m.Pos.X - def.HalfWidth && cell.X < m.Pos.X + def.HalfWidth
                && cell.Y + 1 > m.Pos.Y && cell.Y < m.Pos.Y + def.Height
                && cell.Z + 1 > m.Pos.Z - def.HalfWidth && cell.Z < m.Pos.Z + def.HalfWidth)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Position of the mob at an index (for tests).</summary>
    public Double3 PositionAt(int index) => _mobs[index].Pos;

    /// <summary>Health of the mob at an index (for tests).</summary>
    public int HealthAt(int index) => _mobs[index].Health;

    /// <summary>AI state of the mob at an index (for tests).</summary>
    internal MobAiState StateAt(int index) => _mobs[index].State;

    /// <summary>
    /// Casts a ray against mob boxes. The nearest mob within reach takes damage and is knocked back along the ray.
    /// Death effects (sound, drops) happen at the start of the next Step. <paramref name="dir"/> must be normalised.
    /// </summary>
    public bool TryHit(Double3 eye, Double3 dir, double reach, int damage, double knockback, out double distance)
    {
        distance = 0;
        int best = -1;
        double bestT = reach;
        for (int i = 0; i < _count; i++)
        {
            ref MobState m = ref _mobs[i];
            if (m.Dead)
            {
                continue;
            }
            MobDef def = DelveMobs.Get(m.Kind);
            if (RayBox(eye, dir, m.Pos, def.HalfWidth, def.Height, out double t) && t <= bestT)
            {
                bestT = t;
                best = i;
            }
        }
        if (best < 0)
        {
            return false;
        }

        ref MobState hit = ref _mobs[best];
        hit.Health -= damage;
        hit.HurtFlash = 1.0;
        hit.PendingHurt = true;
        double hl = Math.Sqrt(dir.X * dir.X + dir.Z * dir.Z);
        if (hl > 1e-9)
        {
            hit.KnockX += dir.X / hl * knockback;
            hit.KnockZ += dir.Z / hl * knockback;
        }
        hit.Body.Velocity = hit.Body.Velocity.WithY(Math.Max(hit.Body.Velocity.Y, knockback * 0.5));
        if (hit.Health <= 0)
        {
            hit.Dead = true;
        }
        else if (!DelveMobs.Get(hit.Kind).Hostile)
        {
            hit.State = MobAiState.Flee;
            hit.StateTimer = MobAi.FleeSeconds;
            // Run away from the attacker (the ray origin).
            double ax = hit.Pos.X - eye.X;
            double az = hit.Pos.Z - eye.Z;
            double al = Math.Sqrt(ax * ax + az * az);
            if (al > 1e-9)
            {
                hit.DirX = ax / al;
                hit.DirZ = az / al;
            }
            else
            {
                hit.DirX = hl > 1e-9 ? dir.X / hl : 1.0;
                hit.DirZ = hl > 1e-9 ? dir.Z / hl : 0.0;
            }
        }
        distance = bestT;
        return true;
    }

    private static bool RayBox(Double3 o, Double3 d, Double3 feet, double hw, double height, out double tHit)
    {
        tHit = 0;
        double tMin = 0;
        double tMax = double.MaxValue;
        if (!Slab(o.X, d.X, feet.X - hw, feet.X + hw, ref tMin, ref tMax)
            || !Slab(o.Y, d.Y, feet.Y, feet.Y + height, ref tMin, ref tMax)
            || !Slab(o.Z, d.Z, feet.Z - hw, feet.Z + hw, ref tMin, ref tMax))
        {
            return false;
        }
        tHit = tMin;
        return true;
    }

    private static bool Slab(double o, double d, double lo, double hi, ref double tMin, ref double tMax)
    {
        if (Math.Abs(d) < 1e-12)
        {
            return o >= lo && o <= hi;
        }
        double t1 = (lo - o) / d;
        double t2 = (hi - o) / d;
        if (t1 > t2)
        {
            (t1, t2) = (t2, t1);
        }
        tMin = Math.Max(tMin, t1);
        tMax = Math.Min(tMax, t2);
        return tMin <= tMax;
    }

    /// <summary>Copies views of live mobs; returns the number written.</summary>
    public int CopyViews(Span<MobView> output)
    {
        int n = 0;
        for (int i = 0; i < _count && n < output.Length; i++)
        {
            ref MobState m = ref _mobs[i];
            if (m.Dead)
            {
                continue;
            }
            output[n++] = new MobView(m.Id, m.Kind, m.Pos, m.Yaw, m.WalkPhase, m.HurtFlash, m.Light);
        }
        return n;
    }

    /// <summary>Removes all mobs and resets the spawn timer.</summary>
    public void Clear()
    {
        Array.Clear(_mobs, 0, _count);
        _count = 0;
        _spawnTimer = 0;
    }

    private void Remove(int index)
    {
        _count--;
        _mobs[index] = _mobs[_count];
        _mobs[_count] = default;
    }
}
