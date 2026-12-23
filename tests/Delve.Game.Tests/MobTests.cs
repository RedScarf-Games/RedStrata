using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Flat test terrain: every cell below y = 0 is solid.</summary>
internal sealed class FakeTerrain : IMobTerrain, ICollisionSource
{
    public byte LightValue = 0xFF;
    public bool AreaLit = true;
    public bool SurfaceEnabled;
    public Func<int, int, int, bool>? ExtraSolid;
    public IFluidSource? Fluid;

    public bool IsSolid(int x, int y, int z) => y < 0 || (ExtraSolid?.Invoke(x, y, z) ?? false);

    public bool IsFluid(int x, int y, int z) => false;

    public bool TryGetLight(int x, int y, int z, out int sky, out int block)
    {
        (sky, block) = AreaLit ? (LightValue & 15, LightValue >> 4) : (0, 0);
        return AreaLit;
    }

    public int SurfaceY(int x, int z) => SurfaceEnabled ? 0 : int.MinValue;

    public BodyMover CreateMover(BodySettings settings) => new(settings, this, Fluid);

    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        region.CellRange(out Int3 low, out Int3 high);
        for (int x = low.X; x <= high.X; x++)
        {
            for (int y = low.Y; y <= high.Y; y++)
            {
                for (int z = low.Z; z <= high.Z; z++)
                {
                    if (IsSolid(x, y, z)) into.Add(Aabb.Cell(new Int3(x, y, z)));
                }
            }
        }
    }
}

/// <summary>Tests for mob spawning, AI, physics, damage and drops.</summary>
public sealed class MobTests
{
    private const double Dt = 0.05;

    private static MobSystem NewSystem(ulong seed = 7) => new(DelveContent.Create(), seed);

    private static FakeTerrain Quiet() => new() { LightValue = 0xFF, SurfaceEnabled = false };

    private static FakeTerrain Dark() => new() { LightValue = 0x00, SurfaceEnabled = false };

    private static void Step(MobSystem s, IMobTerrain t, double daylight, Double3 player, GameEventQueue ev, DropSystem drops,
        out double damage, out Double3 knock)
    {
        s.Step(t, daylight, Dt, player, true, ev, drops, out damage, out knock);
    }

    [Test]
    public void NoHostileSpawnInLight()
    {
        var s = NewSystem();
        FakeTerrain t = Dark();
        t.LightValue = 0x50; // block light 5
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        for (int i = 0; i < 1500; i++)
        {
            Step(s, t, 0.15, default, ev, drops, out _, out _);
        }
        Assert.Equal(0, s.Count);
    }

    [Test]
    public void HostileSpawnsInDarkCave()
    {
        var s = NewSystem();
        FakeTerrain t = Dark();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        for (int i = 0; i < 600; i++)
        {
            Step(s, t, 0.15, default, ev, drops, out _, out _);
        }
        Assert.True(s.Count > 0, "expected hostile spawns");
        Span<MobView> views = stackalloc MobView[64];
        int n = s.CopyViews(views);
        Assert.Equal(s.Count, n);
        for (int i = 0; i < n; i++)
        {
            Assert.True(DelveMobs.Get(views[i].Kind).Hostile);
        }
    }

    [Test]
    public void CapsRespected()
    {
        var s = NewSystem();
        FakeTerrain t = Dark();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        int maxSeen = 0;
        for (int i = 0; i < 4000; i++)
        {
            s.Step(t, 0.15, 0.5, new Double3(0, 0, 0), false, ev, drops, out _, out _);
            maxSeen = Math.Max(maxSeen, s.Count);
            Assert.True(s.Count <= MobSystem.MaxHostile, "hostile cap exceeded");
        }
        Assert.Equal(MobSystem.MaxHostile, maxSeen);
    }

    [Test]
    public void PassivesSpawnOnSurfaceInDaylight()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        t.SurfaceEnabled = true;
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        for (int i = 0; i < 3000; i++)
        {
            s.Step(t, 1.0, 0.5, default, false, ev, drops, out _, out _);
            Assert.True(s.Count <= MobSystem.MaxPassive);
        }
        Assert.Equal(MobSystem.MaxPassive, s.Count);
    }

    [Test]
    public void MobChasesAndAttacksWithCooldown()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        Assert.True(s.SpawnAt(MobKind.Crawler, new Double3(8, 0, 0)));
        double total = 0;
        double lastHit = -100;
        double minGap = 100;
        int hits = 0;
        for (int i = 0; i < 300; i++)
        {
            double now = i * Dt;
            Step(s, t, 1.0, new Double3(0, 0, 0), ev, drops, out double dmg, out _);
            if (dmg > 0)
            {
                total += dmg;
                hits++;
                if (lastHit > -50)
                {
                    minGap = Math.Min(minGap, now - lastHit);
                }
                lastHit = now;
            }
        }
        Assert.True(hits >= 3, "mob should hit repeatedly");
        Assert.Equal(hits * (double)DelveMobs.Get(MobKind.Crawler).AttackDamage, total);
        Assert.True(minGap >= 0.95, "cooldown must be respected");
    }

    [Test]
    public void KnockbackPointsAwayFromMob()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Crawler, new Double3(1.0, 0, 0));
        double dmg = 0;
        Double3 kb = default;
        for (int i = 0; i < 10 && dmg == 0; i++)
        {
            Step(s, t, 1.0, new Double3(0, 0, 0), ev, drops, out dmg, out kb);
        }
        Assert.True(dmg > 0);
        Assert.True(kb.X < 0, "knockback pushes the player away from the mob");
        Assert.Near(0.6, Math.Abs(kb.X), 1e-9);
        Assert.Near(0.35, kb.Y, 1e-9);
    }

    [Test]
    public void MobDoesNotSeeThroughWall()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        t.ExtraSolid = (x, y, z) => x == 4 && y >= 0 && y < 4;
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Crawler, new Double3(8.5, 0, 0.5));
        double total = 0;
        for (int i = 0; i < 40; i++)
        {
            Step(s, t, 1.0, new Double3(0.5, 0, 0.5), ev, drops, out double d, out _);
            total += d;
        }
        Assert.Equal(0.0, total);
    }

    [Test]
    public void TryHitHitsNearestAndKillsWithDrops()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Grazer, new Double3(0, 0, 5));
        s.SpawnAt(MobKind.Grazer, new Double3(0, 0, 3));
        var eye = new Double3(0, 0.5, 0);
        var dir = new Double3(0, 0, 1);
        Assert.True(s.TryHit(eye, dir, 6.0, 4, 0.0, out double dist));
        Assert.InRange(dist, 2.5, 3.0);
        Assert.Equal(10, s.HealthAt(0));
        Assert.Equal(6, s.HealthAt(1));
        Assert.False(s.TryHit(eye, new Double3(1, 0, 0), 6.0, 4, 0.0, out _));
        Assert.False(s.TryHit(eye, dir, 2.0, 4, 0.0, out _));

        Assert.True(s.TryHit(eye, dir, 6.0, 20, 0.0, out _));
        Step(s, t, 1.0, new Double3(0, 0, -50), ev, drops, out _, out _);
        Assert.Equal(1, s.Count);
        Assert.True(drops.Count >= 1, "death spawns drops");
        bool sawDeath = false;
        while (ev.TryPop(out GameEvent e))
        {
            sawDeath |= e.Sound == GameSound.MobDeath;
        }
        Assert.True(sawDeath);
    }

    [Test]
    public void HurtEmitsEventAndFlash()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Grazer, new Double3(0, 0, 3));
        s.TryHit(new Double3(0, 0.5, 0), new Double3(0, 0, 1), 6.0, 1, 0.0, out _);
        Span<MobView> v = stackalloc MobView[4];
        Assert.Equal(1, s.CopyViews(v));
        Assert.Equal(1.0, v[0].HurtFlash);
        Step(s, t, 1.0, new Double3(0, 0, 0), ev, drops, out _, out _);
        bool hurt = false;
        while (ev.TryPop(out GameEvent e))
        {
            hurt |= e.Sound == GameSound.MobHurt;
        }
        Assert.True(hurt);
    }

    [Test]
    public void PassiveFleesWhenHit()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Grazer, new Double3(0, 0, 3));
        s.TryHit(new Double3(0, 0.5, 0), new Double3(0, 0, 1), 6.0, 1, 0.0, out _);
        for (int i = 0; i < 40; i++)
        {
            Step(s, t, 1.0, new Double3(0, 0, 0), ev, drops, out _, out _);
        }
        Assert.True(s.PositionAt(0).Z > 5.0, "grazer should run away from the attacker");
    }

    [Test]
    public void MobFallsAndStandsOnFloor()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Hare, new Double3(0.5, 6, 0.5));
        Step(s, t, 1.0, new Double3(0, 0, 40), ev, drops, out _, out _);
        Assert.True(s.PositionAt(0).Y < 6.0, "falls");
        for (int i = 0; i < 60; i++)
        {
            Step(s, t, 1.0, new Double3(0, 0, 40), ev, drops, out _, out _);
        }
        Assert.Near(0.0, s.PositionAt(0).Y, 1e-3);
    }

    [Test]
    public void MobStepsUpOneBlock()
    {
        FakeTerrain t = Quiet();
        t.ExtraSolid = (x, y, z) => x >= 2 && y == 0;
        BodyMover mover = t.CreateMover(DelveMobs.BodyOf(DelveMobs.Get(MobKind.Crawler)));
        var body = new BodyState { Feet = new Double3(0.5, 0, 0.5) };
        for (int i = 0; i < 80; i++)
        {
            body.Velocity = new Double3(2.0, body.Velocity.Y, 0);
            mover.Step(ref body, Dt);
        }
        Assert.True(body.Feet.X > 3.0, "crossed the step");
        Assert.Near(1.0, body.Feet.Y, 1e-3);
    }

    [Test]
    public void MobFloatsAndWadesAtHalfSpeed()
    {
        FakeTerrain dry = Quiet();
        FakeTerrain t = Quiet();
        t.Fluid = new BoxFluidSource(new Aabb(new Double3(-100, 0, -100), new Double3(100, 3, 100)), 1000);
        double Fled(FakeTerrain terrain, out double height)
        {
            var s = NewSystem();
            s.SpawnAt(MobKind.Grazer, new Double3(0, 0, 3));
            var ev = new GameEventQueue();
            var drops = new DropSystem();
            for (int i = 0; i < 20; i++) Step(s, terrain, 1.0, new Double3(0, 0, -50), ev, drops, out _, out _);
            double start = s.PositionAt(0).Z;
            s.TryHit(new Double3(0, 0.9, 0), new Double3(0, 0, 1), 6.0, 1, 0.0, out _);
            for (int i = 0; i < 60; i++) Step(s, terrain, 1.0, new Double3(0, 0, -50), ev, drops, out _, out _);
            height = s.PositionAt(0).Y;
            return s.PositionAt(0).Z - start;
        }

        double walked = Fled(dry, out double ground);
        double waded = Fled(t, out double floating);
        Assert.Near(0, ground, 1e-6);
        Assert.InRange(floating, 1.5, 3.0);
        Assert.InRange(waded / walked, 0.35, 0.65);
    }

    [Test]
    public void SameSeedSamePositions()
    {
        MobSystem a = NewSystem(99);
        MobSystem b = NewSystem(99);
        FakeTerrain t = Dark();
        var evA = new GameEventQueue();
        var evB = new GameEventQueue();
        var dropsA = new DropSystem();
        var dropsB = new DropSystem();
        for (int i = 0; i < 400; i++)
        {
            Step(a, t, 0.15, default, evA, dropsA, out _, out _);
            Step(b, t, 0.15, default, evB, dropsB, out _, out _);
        }
        Assert.True(a.Count > 0);
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a.PositionAt(i), b.PositionAt(i));
        }
        MobSystem c = NewSystem(100);
        var evC = new GameEventQueue();
        var dropsC = new DropSystem();
        for (int i = 0; i < 400; i++)
        {
            Step(c, t, 0.15, default, evC, dropsC, out _, out _);
        }
        bool same = c.Count == a.Count;
        for (int i = 0; same && i < a.Count; i++)
        {
            same = a.PositionAt(i) == c.PositionAt(i);
        }
        Assert.False(same, "different seed gives different mobs");
    }

    [Test]
    public void FarMobsDespawn()
    {
        var s = NewSystem();
        FakeTerrain t = Quiet();
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        s.SpawnAt(MobKind.Hare, new Double3(200, 0, 0));
        Step(s, t, 1.0, default, ev, drops, out _, out _);
        Assert.Equal(0, s.Count);
        s.Clear();
        Assert.Equal(0, s.Count);
    }
}
