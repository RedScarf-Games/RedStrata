using System;
using System.Reflection;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Pools of water and lava blocks, as the generator makes them, in the real game.</summary>
public sealed class PoolTests
{
    private const int Surface = 101;

    /// <summary>A stone slab with a pool from z = 1 to 6 that is filled up to the slab's top. The player stands beside it.</summary>
    private static DelveGame Pool(int depth, BlockKind fluid = BlockKind.Water)
    {
        DelveGame g = TestWorld.Open(3);
        for (int x = -4; x <= 4; x++)
        {
            for (int z = -4; z <= 11; z++)
            {
                for (int y = Surface - depth - 1; y < Surface; y++)
                {
                    bool pool = x is > -4 and < 4 && z is >= 1 and <= 6 && y >= Surface - depth;
                    Stage.Set(g, new Int3(x, y, z), pool ? fluid : BlockKind.Slate);
                }
            }
        }

        g.Teleport(new Double3(0.5, Surface, 0.5));
        TestWorld.Idle(g, 0.2);
        return g;
    }

    private static T Part<T>(DelveGame g, string field) =>
        (T)typeof(DelveGame).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(g)!;

    private static readonly PlayerInput Ahead = new(0, 0, true, false, false, false, false, false);

    [Test]
    public void ThePlayerGetsOutAtTheEdge()
    {
        foreach (int depth in new[] { 1, 2, 5 })
        {
            using DelveGame g = Pool(depth);
            g.Teleport(new Double3(0.5, Surface - depth, 3.5));
            int ticks = 0;
            for (; ticks < 60 * 20 && !(g.Player.OnGround && g.Player.Feet.Y >= Surface - 0.01); ticks++) g.Update(DelveGame.Step, Ahead with { Jump = true });
            Assert.True(g.Player.Feet.Z > 6.5 && g.Player.OnGround, "out of a pool of depth " + depth);
        }
    }

    private static int TicksUntil(DelveGame g, PlayerInput input, Func<bool> done, int limit = 60 * 20, bool immortal = false)
    {
        int ticks = 0;
        for (; ticks < limit && !done(); ticks++)
        {
            if (immortal) g.Vitals = PlayerVitals.Fresh();
            g.Update(DelveGame.Step, input);
        }

        Assert.True(done(), "not reached in " + limit + " ticks");
        return ticks;
    }

    private static readonly PlayerInput Dive = TestWorld.Idle() with { Sneak = true };
    private static readonly PlayerInput Rise = TestWorld.Idle() with { Jump = true };

    [Test]
    public void SneakDivesToTheFloorAndJumpComesUpAgain()
    {
        foreach (BlockKind fluid in new[] { BlockKind.Water, BlockKind.Lava })
        {
            using DelveGame g = Pool(5, fluid);
            g.Update(DelveGame.Step, Ahead);
            TicksUntil(g, Ahead, () => g.Player.Feet.Z > 3, immortal: true); // walks in from the edge
            double from = g.Player.Feet.Y;
            Assert.True(from > Surface - 2, "floats near the surface");
            int down = TicksUntil(g, Dive, () => g.Player.Feet.Y < Surface - 4.99, immortal: true);
            Assert.InRange((from - g.Player.Feet.Y) / (down / 60.0), 2.0, 4.3 * 0.6 + 0.01);
            TestWorld.Idle(g, 0.5);
            Assert.Near(Surface - 5, g.Player.Feet.Y, 0.01);
            int up = TicksUntil(g, Rise, () => g.Player.Feet.Y > Surface - 1.2, immortal: true);
            Assert.InRange(up / 60.0, 1.0, 2.5);
        }
    }

    [Test]
    public void SneakingOnLandStaysSlowAndDoesNotDive()
    {
        using DelveGame g = Pool(5);
        g.Teleport(new Double3(0.5, Surface, -3));
        PlayerInput sneak = Ahead with { Sneak = true };
        for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, sneak);
        Assert.Near(-3 + 1.8, g.Player.Feet.Z, 0.05);
        Assert.Near(Surface, g.Player.Feet.Y, 1e-6);
    }

    [Test]
    public void ADiverDrownsAndRecoversAtTheSurface()
    {
        using DelveGame g = Pool(5);
        g.Teleport(new Double3(0.5, Surface - 1.5, 3.5));
        TicksUntil(g, Dive, () => g.Player.HeadInWater);
        int air = TicksUntil(g, Dive, () => g.Vitals.Air <= 0);
        Assert.InRange(air / 60.0, 9.5, 10.5);
        TicksUntil(g, Dive, () => g.Player.Health <= 16);
        TicksUntil(g, Rise, () => !g.Player.HeadInWater);
        double health = g.Player.Health;
        for (int i = 0; i < 60 * 3; i++) g.Update(DelveGame.Step, Rise);
        Assert.Near(PlayerVitals.Fresh().Air, g.Vitals.Air, 1e-6);
        Assert.True(g.Player.Health >= health, "no damage at the surface");
        TicksUntil(g, Ahead with { Jump = true }, () => g.Player.OnGround && g.Player.Feet.Z > 6.5);
    }

    [Test]
    public void ADiverPicksUpAndMinesOnTheFloor()
    {
        using DelveGame g = Pool(5);
        var drops = Part<DropSystem>(g, "_drops");
        g.Teleport(new Double3(0.5, Surface - 1.5, 3.5));
        TicksUntil(g, Dive, () => g.Player.Feet.Y < Surface - 4.99);
        var log = new ItemId(DelveItems.Log);
        int before = g.Inventory.CountOf(log);
        drops.Spawn(new ItemStack(log, 1, -1), new Double3(1.5, Surface - 5, 3.5), default);
        TicksUntil(g, Dive, () => g.Inventory.CountOf(log) == before + 1, 90);

        g.Inventory.Set(0, new ItemStack(new ItemId(DelveItems.IronPickaxe), 1, 100));
        g.SelectSlot(0);
        PlayerInput dig = Dive with { Pitch = Stage.Down, Attack = true };
        g.Update(DelveGame.Step, dig);
        Int3 floor = g.Target.Cell;
        Assert.Equal(Surface - 6, floor.Y);
        int wet = TicksUntil(g, dig, () => g.World.Voxels.Cell(floor).Material.IsAir);

        g.Teleport(new Double3(0.5, Surface, 0.5));
        TestWorld.Idle(g, 0.5);
        dig = dig with { Sneak = false };
        g.Update(DelveGame.Step, dig);
        Int3 ground = g.Target.Cell;
        int dry = TicksUntil(g, dig, () => g.World.Voxels.Cell(ground).Material.IsAir);
        Assert.InRange(wet, dry - 1, dry + 1);
    }

    [Test]
    public void DrowningTriggersUnderWater()
    {
        using DelveGame g = Pool(5);
        g.Teleport(new Double3(0.5, Surface - 5, 3.5));
        int air = -1, hurt = -1;
        for (int i = 0; i < 60 * 20 && hurt < 0; i++)
        {
            g.Update(DelveGame.Step, TestWorld.Idle());
            if (air < 0 && g.Vitals.Air <= 0) air = i;
            if (g.Player.Health < 20) hurt = i;
        }
        Assert.InRange(air / 60.0, 9.5, 10.5);
        Assert.InRange(hurt / 60.0, 10.5, 11.5);
    }

    [Test]
    public void LavaHurtsTwiceASecond()
    {
        foreach (int depth in new[] { 1, 3 })
        {
            using DelveGame g = Pool(depth, BlockKind.Lava);
            g.Teleport(new Double3(0.5, Surface - depth, 3.5));
            TestWorld.Idle(g, 1.1);
            Assert.Equal(12.0, g.Player.Health);
        }
    }

    [Test]
    public void MobsAndDropsFloat()
    {
        foreach (int depth in new[] { 1, 5 })
        {
            using DelveGame g = Pool(depth);
            g.Teleport(new Double3(0.5, Surface, -3.5));
            var mobs = Part<MobSystem>(g, "_mobs");
            var drops = Part<DropSystem>(g, "_drops");
            drops.Clear();
            drops.Spawn(new ItemStack(new ItemId(DelveItems.Log), 1, -1), new Double3(2.5, Surface - depth, 4.5), default);
            foreach (MobKind kind in new[] { MobKind.Hare, MobKind.Grazer })
            {
                mobs.Clear();
                mobs.SpawnAt(kind, new Double3(0.5, Surface - depth, 3.5));
                TestWorld.Idle(g, 9);
                Assert.True(mobs.PositionAt(0).Y > Surface - 0.9, kind + " floats or has climbed out");
            }

            var views = new DropView[4];
            Assert.Equal(1, drops.CopyViews(views));
            Assert.True(views[0].Position.Y > Surface - 0.5, "the drop floats");
        }
    }
}
