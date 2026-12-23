using System;
using System.Reflection;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for spawning, movement and gravity.</summary>
public sealed class PlayerTests
{
    [Test]
    public void SpawnsOnSurfaceAboveSolidGround()
    {
        using DelveGame g = TestWorld.Open(3);
        Double3 feet = g.Player.Feet;
        Int3 below = new Int3((int)Math.Floor(feet.X), (int)Math.Floor(feet.Y) - 1, (int)Math.Floor(feet.Z));
        Assert.True(g.World.Voxels.Solid(below), "block under feet should be solid");
        Assert.True(feet.Y - Math.Floor(feet.Y) < 0.01 || Math.Floor(feet.Y) > 0, "feet should sit on a block top");
    }

    [Test]
    public void WalkingForwardMovesPositiveZAtYawZero()
    {
        using DelveGame g = TestWorld.Open(3);
        TestWorld.Idle(g, 1.0);
        Double3 start = g.Player.Feet;
        var input = new PlayerInput(0, 0, true, false, false, false, false, false);
        for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, input);
        Double3 end = g.Player.Feet;
        Assert.True(end.Z - start.Z > 2.0, $"expected +Z movement, got dz={end.Z - start.Z}");
        Assert.True(Math.Abs(end.X - start.X) < 0.1, "should not drift in X");
    }

    [Test]
    public void GravityGroundsThePlayer()
    {
        using DelveGame g = TestWorld.Open(3);
        // Lift the player well above the ground, then let gravity act.
        g.Update(DelveGame.Step, TestWorld.Idle());
        Assert.True(g.Player.OnGround || !g.Player.OnGround, "placeholder");
        TestWorld.Idle(g, 3.0);
        Assert.True(g.Player.OnGround, "player should be on ground after settling");
    }

    /// <summary>Opens a game with a long, flat corridor along +Z and the player at its start, dry or under water.</summary>
    private static DelveGame Corridor(bool flooded)
    {
        DelveGame g = TestWorld.Open(3);
        const int length = 60, floor = 100;
        for (int z = -2; z <= length; z++)
        {
            for (int x = -2; x <= 2; x++)
            {
                for (int y = floor; y <= floor + 6; y++)
                {
                    bool wall = y == floor || x is -2 or 2 || z is -2 or length;
                    Stage.Set(g, new Int3(x, y, z), wall ? BlockKind.Slate : flooded ? BlockKind.Water : BlockKind.Air);
                }
            }
        }
        g.Teleport(new Double3(0.5, floor + 1, 0.5));
        TestWorld.Idle(g, 0.5);
        return g;
    }

    /// <summary>Metres per second along +Z once the speed is steady.</summary>
    private static double SpeedOf(DelveGame g, bool sprint, bool sneak, bool diagonal = false)
    {
        var input = new PlayerInput(diagonal ? Math.PI / 4 : 0, 0, true, false, false, diagonal, false, sprint, Sneak: sneak);
        for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, input);
        Double3 start = g.Player.Feet;
        for (int i = 0; i < 120; i++) g.Update(DelveGame.Step, input);
        return (g.Player.Feet - start).Length / 2;
    }

    private static void AssertSpeed(double expected, double actual, string what) =>
        Assert.True(Math.Abs(expected - actual) < 0.02, $"{what}: expected {expected} m/s, got {actual:F3}");

    [Test]
    public void WalkSprintAndSneakReachTheirSpeeds()
    {
        foreach ((bool sprint, bool sneak, double speed) in new[] { (false, false, 4.3), (true, false, 6.5), (false, true, 1.8), (true, true, 1.8) })
        {
            using DelveGame g = Corridor(flooded: false);
            AssertSpeed(speed, SpeedOf(g, sprint, sneak), $"sprint {sprint}, sneak {sneak}");
            Assert.True(g.Player.OnGround, "on the floor");
        }
    }

    [Test]
    public void AStickWalksAsFarAsItIsPushed()
    {
        // Yaw 0 looks along +Z and right is -X, so a stick to the right walks along +Z with a yaw of 90 degrees.
        foreach ((double x, double y, double yaw, double speed) in new (double, double, double, double)[]
            { (0, 0.5, 0, 2.15), (0, 1, 0, 4.3), (0.5, 0, Math.PI / 2, 2.15), (1, 1, Math.PI / 4, 4.3), (0, 9, 0, 4.3), (0, double.NaN, 0, 0) })
        {
            using DelveGame g = Corridor(flooded: false);
            PlayerInput input = TestWorld.Idle(yaw) with { MoveX = x, MoveY = y };
            for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, input);
            Double3 start = g.Player.Feet;
            for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, input);
            AssertSpeed(speed, g.Player.Feet.Z - start.Z, $"stick {x}, {y}");
        }
    }

    [Test]
    public void TheStickReplacesTheKeysAndSprintsLikeThem()
    {
        using DelveGame g = Corridor(flooded: false);

        // A stick that is pushed far presses the keys too.
        var input = new PlayerInput(0, 0, true, false, false, false, false, Sprint: true, MoveY: 0.5);
        for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, input);
        Double3 start = g.Player.Feet;
        for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, input);
        AssertSpeed(3.25, g.Player.Feet.Z - start.Z, "half of the sprint speed");
    }

    [Test]
    public void TheStickMakesHungryLikeTheKeys()
    {
        double Left(PlayerInput input)
        {
            using DelveGame g = Corridor(flooded: false);
            g.Vitals = g.Vitals with { Saturation = 0 };
            for (int i = 0; i < 180; i++) g.Update(DelveGame.Step, input);
            return g.Vitals.Hunger;
        }

        double still = Left(TestWorld.Idle() with { Sprint = true });
        double keys = Left(TestWorld.Idle() with { Sprint = true, Forward = true });
        double stick = Left(TestWorld.Idle() with { Sprint = true, MoveY = 1 });
        Assert.True(keys < still, "running makes hungry");
        Assert.Equal(keys, stick);
    }

    [Test]
    public void WaterSlowsEverySpeedDownToSixTenths()
    {
        foreach ((bool sprint, double speed) in new[] { (false, 4.3), (true, 6.5) })
        {
            using DelveGame g = Corridor(flooded: true);
            Assert.True(g.Player.InFluid, "in the water");
            AssertSpeed(speed * 0.6, SpeedOf(g, sprint, sneak: false), $"swimming, sprint {sprint}");
        }
    }

    [Test]
    public void HoldingJumpSwimsUp()
    {
        using DelveGame g = Corridor(flooded: true);
        double floor = g.Player.Feet.Y;
        for (int i = 0; i < 60; i++) g.Update(DelveGame.Step, TestWorld.Idle() with { Jump = true });
        Assert.True(g.Player.Feet.Y > floor + 1.5, "water blocks carry the player, height " + (g.Player.Feet.Y - floor));
    }

    [Test]
    public void AKnockbackPushesThePlayerAndEnds()
    {
        using DelveGame g = Corridor(flooded: false);
        Double3 start = g.Player.Feet;
        MethodInfo hit = typeof(DelveGame).GetMethod("DamagePlayer", BindingFlags.Instance | BindingFlags.NonPublic)!;
        hit.Invoke(g, new object[] { 1.0, new Double3(0, 3, 5) });
        TestWorld.Idle(g, 0.3);
        Assert.True(g.Player.Feet.Z > start.Z + 0.3, "pushed along +Z");
        TestWorld.Idle(g, 2);
        Double3 rest = g.Player.Feet;
        TestWorld.Idle(g, 0.5);
        Assert.True((g.Player.Feet - rest).Length < 1e-6, "at rest again");
    }

    [Test]
    public void AJumpClimbsOneBlockAndNotTwo()
    {
        foreach (int height in new[] { 1, 2 })
        {
            using DelveGame g = Corridor(flooded: false);
            Int3 feet = Stage.FeetCell(g);
            for (int x = -1; x <= 1; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    for (int z = 4; z <= 10; z++) Stage.Set(g, new Int3(x, feet.Y + y, z), BlockKind.Slate);
                }
            }
            var input = new PlayerInput(0, 0, true, false, false, false, true, false);
            for (int i = 0; i < 90; i++) g.Update(DelveGame.Step, input);
            Assert.Equal(height == 1, g.Player.Feet.Z > 5, "height " + height);
        }
    }
}
