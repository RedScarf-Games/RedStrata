using System;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Gameplay.Tests;

/// <summary><see cref="Player"/> movement over flat ground with a few obstacles.</summary>
public static class PlayerTests
{
    private const double Dt = 1.0 / 60;
    private static readonly Double3 Start = new(0.5, Flat.Top, 0.5);
    private static readonly MoveInput Ahead = new(1, 0, 0, false); // along +Z

    [Test]
    public static void WalkRunAndSneakReachTheirSpeed()
    {
        WithPlayer(null, null, (_, player) =>
        {
            foreach (double speed in new[] { 1.3, 4.3, 7.0, 10.0 })
            {
                Assert.Near(speed, WalkOneSecond(player, Ahead, speed), 1e-6);
                Assert.Near(speed, WalkOneSecond(player, new MoveInput(1, 1, 0.7, false), speed), 1e-6, "diagonal");
                Assert.Near(speed / 2, WalkOneSecond(player, new MoveInput(0.5, 0, 2, false), speed), 1e-6, "half-pressed stick");
            }

            Assert.Near(10, WalkOneSecond(player, Ahead, 50), 1e-6, "limited to MaxSpeed");
        });
    }

    [Test]
    public static void DirectionsFollowTheInputYawOnly()
    {
        WithPlayer(null, null, (_, player) =>
        {
            player.Yaw = 1.234;
            player.Step(new MoveInput(1, 0, Math.PI / 2, false), 6, 0.5);
            Assert.Near(3.5, player.Feet.X, 1e-6);
            Assert.Near(0.5, player.Feet.Z, 1e-6);
            Assert.Equal(1.234, player.Yaw);

            player.Teleport(Start);
            player.Step(new MoveInput(0, 1, 0, false), 6, 0.5); // right of +Z is -X, as the camera sees it
            Assert.Near(-2.5, player.Feet.X, 1e-6);
        });
    }

    [Test]
    public static void DistanceDoesNotDependOnTheStepRate()
    {
        WithPlayer(null, null, (_, player) =>
        {
            double[] distance = new double[2];
            for (int i = 0; i < 2; i++)
            {
                int rate = i == 0 ? 20 : 60;
                player.Teleport(Start);
                for (int s = 0; s < 3 * rate; s++)
                {
                    Double3 before = player.Eye;
                    player.Step(in Ahead, 4.3, 1.0 / rate);
                    Double3 middle = player.EyeAt(0.25);
                    Assert.Equal(before, player.EyeAt(0));
                    Assert.Equal(player.Eye, player.EyeAt(1));
                    Assert.True(middle.Z > before.Z && middle.Z < player.Eye.Z, "between the steps");
                }

                distance[i] = player.Feet.Z - Start.Z;
            }

            Assert.Near(12.9, distance[0], 1e-6);
            Assert.Near(distance[0], distance[1], 1e-6);
        });
    }

    [Test]
    public static void EyeAtLimitsAlphaAndTeleportDoesNotSmooth()
    {
        WithPlayer(null, null, (_, player) =>
        {
            player.Step(in Ahead, 5, Dt);
            Assert.Equal(player.EyeAt(0), player.EyeAt(-3));
            Assert.Equal(player.Eye, player.EyeAt(7));
            Assert.Equal(player.Eye, player.EyeAt(double.NaN));
            player.Velocity = new Double3(1, 2, 3);
            player.Teleport(new Double3(40.5, Flat.Top, 0.5));
            Assert.Equal(player.Eye, player.EyeAt(0));
            Assert.Equal(default, player.Velocity);
            Assert.Throws<ArgumentException>(() => player.Teleport(new Double3(0, double.NaN, 0)));
            Assert.Throws<ArgumentException>(() => player.Teleport(new Double3(1e300, 0, 0)));
        });
    }

    [Test]
    public static void BadInputReadsAsZeroAndIsLimited()
    {
        WithPlayer(null, null, (_, player) =>
        {
            Settle(player);
            Double3 rest = player.Feet;
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                player.Step(new MoveInput(bad, bad, 0, false), 5, Dt);
                player.Step(new MoveInput(bad, 0, bad, false), 5, Dt);
                Assert.Equal(rest, player.Feet);
            }

            player.Step(in Ahead, double.NaN, Dt);
            player.Step(in Ahead, -5, Dt);
            Assert.Equal(rest, player.Feet);

            Assert.Near(5, WalkOneSecond(player, new MoveInput(1, 0, double.NaN, false), 5), 1e-6, "bad yaw reads as 0");
            Assert.Near(5, WalkOneSecond(player, new MoveInput(1e300, -1e300, 0, false), 5), 1e-6);
            Assert.Near(5, WalkOneSecond(player, new MoveInput(1, 0, 1e300, false), 5), 1e-6);
            Assert.Near(10, WalkOneSecond(player, Ahead, double.PositiveInfinity), 1e-6);

            player.Look(double.NaN, double.PositiveInfinity);
            Assert.Equal(0.0, player.Yaw);
            Assert.Equal(0.0, player.Pitch);
            player.Pitch = 9;
            Assert.Equal(1.55, player.Pitch);
            player.Velocity = new Double3(double.NaN, double.NegativeInfinity, 1e300);
            Assert.True(player.Velocity.IsFinite);
            player.Step(default, 0, 1); // must end, however large the wish was
            Assert.True(player.Feet.IsFinite);
            Assert.Throws<ArgumentOutOfRangeException>(() => player.Step(default, 0, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => player.Step(default, 0, -1));
        });
    }

    [Test]
    public static void OneBlockLedgeNeedsAJumpOrAStepHeightOfOne()
    {
        Func<int, int, int> ledge = (_, z) => z >= 3 ? Flat.Top + 1 : Flat.Top;
        WithPlayer(ledge, null, (_, player) =>
        {
            Settle(player);
            for (int i = 0; i < 90; i++) player.Step(in Ahead, 4, Dt);
            Assert.Near(3 - 0.3, player.Feet.Z, 1e-3, "the ledge stops a walk");
            for (int i = 0; i < 60; i++) player.Step(Ahead with { Jump = i == 0 }, 4, Dt);
            Assert.Near(Flat.Top + 1, player.Feet.Y, 1e-3);
            Assert.True(player.Feet.Z > 3.5);
        });

        WithPlayer(ledge, new PlayerSettings { StepHeight = 1 }, (_, player) =>
        {
            Settle(player);
            for (int i = 0; i < 90; i++)
            {
                player.Step(in Ahead, 4, Dt);
                Assert.True(player.OnGround, "stepping up is not a jump");
            }

            Assert.Near(Flat.Top + 1, player.Feet.Y, 1e-3);
            Assert.Near(6.5, player.Feet.Z, 1e-3, "no speed lost");
        });
    }

    [Test]
    public static void JumpRisesAndLands()
    {
        foreach (int rate in new[] { 20, 60 }) WithPlayer(null, null, (_, player) =>
        {
            Settle(player);
            double top = 0;
            player.Step(new MoveInput(0, 0, 0, true), 0, 1.0 / rate);
            Assert.False(player.OnGround);
            for (int i = 0; i < rate; i++)
            {
                top = Math.Max(top, player.Feet.Y - Flat.Top);
                player.Step(default, 0, 1.0 / rate);
            }

            Assert.Near(1.225, top, 0.01); // 7^2 / (2 * 20)
            Assert.True(player.OnGround);
            Assert.Near(Flat.Top, player.Feet.Y, 1e-3);
        });
    }

    [Test]
    public static void PushMovesAndFadesAtAnyStepRate()
    {
        double[] distance = new double[3];
        int[] rates = [20, 60, 144];
        for (int r = 0; r < rates.Length; r++)
        {
            int rate = rates[r];
            WithPlayer(null, null, (_, player) =>
            {
                Settle(player);
                player.Velocity += new Double3(6, 0, 0);
                for (int i = 0; i < 2 * rate; i++) player.Step(default, 0, 1.0 / rate);
                Assert.Equal(default, player.Velocity);
                distance[r] = player.Feet.X - Start.X;
            });
        }

        // 6^2 / (2 * 30) = 0.6
        foreach (double d in distance) Assert.Near(0.6, d, 0.01);

        WithPlayer(null, null, (_, player) =>
        {
            Settle(player);
            player.Velocity += new Double3(6, 4, 0);
            player.Step(default, 0, Dt);
            Assert.True(player.Feet.Y > Flat.Top + 0.05, "lifts off the ground");
            for (int i = 0; i < 60; i++) player.Step(default, 0, Dt);
            Assert.True(player.OnGround);
            Assert.True(player.Feet.X > Start.X + 1.5, "flies farther than it slides");
        });
    }

    [Test]
    public static void VelocityWritesNeverPushBackwards()
    {
        Func<int, int, int> wall = (_, z) => z >= 3 ? 30 : Flat.Top;
        foreach (double up in new[] { 0.0, 5.0 })
        {
            WithPlayer(wall, null, (_, player) =>
            {
                Settle(player);
                for (int i = 0; i < 60; i++) player.Step(in Ahead, 4, Dt);
                double z = player.Feet.Z;
                player.Velocity += new Double3(0, up, 0);
                for (int i = 0; i < 60; i++) player.Step(default, 4, Dt);
                Assert.Near(z, player.Feet.Z, 1e-9, "stopped by a wall");
            });
        }

        WithPlayer(null, null, (_, player) =>
        {
            Settle(player);
            for (int i = 0; i < 10; i++)
            {
                double before = player.Feet.Z;
                player.Step(in Ahead, 7, Dt);
                Assert.Near(7 * Dt, player.Feet.Z - before, 1e-9);
                player.Velocity = player.Velocity; // changes nothing
            }

            player.Step(Ahead with { Jump = true }, 7, Dt);
            player.Velocity = default;
            double z = player.Feet.Z;
            for (int i = 0; i < 60; i++) player.Step(default, 7, Dt);
            Assert.Near(z, player.Feet.Z, 1e-9, "stopped in mid-air");

            player.Velocity = player.Velocity.WithY(8);
            for (int i = 0; i < 30; i++) player.Step(in Ahead, 7, Dt);
            Assert.Near(3.5, player.Feet.Z - z, 1e-6, "a launch upwards keeps the run");
        });
    }

    [Test]
    public static void FlyingRisesWithJumpAndNoclipPassesWalls()
    {
        WithPlayer((_, z) => z >= 3 ? 30 : Flat.Top, null, (_, player) =>
        {
            player.Mode = CharacterMode.Flying;
            for (int i = 0; i < 60; i++) player.Step(new MoveInput(0, 0, 0, true), 6, Dt);
            Assert.Near(Flat.Top + 6, player.Feet.Y, 1e-6);
            for (int i = 0; i < 60; i++) player.Step(in Ahead, 6, Dt);
            Assert.Near(2.7, player.Feet.Z, 1e-3, "flying collides");
            player.Mode = CharacterMode.Noclip;
            for (int i = 0; i < 60; i++) player.Step(in Ahead, 6, Dt);
            Assert.Near(8.7, player.Feet.Z, 1e-3);
        });
    }

    [Test]
    public static void SwimsAndRisesInWater()
    {
        using var test = new TestWorld();
        GameWorldOptions options = test.Options();
        MaterialId water = test.Blocks.Set.Add("water", 0x3060C0, MaterialFlags.Fluid);
        using GameWorld world = GameWorld.Open(options);
        world.LoadArea(Start);
        for (int x = -3; x <= 3; x++)
        {
            for (int z = -3; z <= 12; z++)
            {
                for (int y = Flat.Top; y < Flat.Top + 8; y++) world.Voxels.SetSpan(new Int3(x, y, z), MaterialId.Air, water);
            }
        }

        var player = new Player(world, Start.WithY(Flat.Top + 1));
        for (int i = 0; i < 120; i++) player.Step(in Ahead, 7, Dt);
        Assert.True(player.InFluid);
        Assert.InRange(player.Feet.Z - Start.Z, 4, 5.01);
        Assert.Near(2.5, player.Velocity.Z, 0.01, "limited to SwimSpeed");
        for (int i = 0; i < 120; i++) player.Step(new MoveInput(0, 0, 0, true), 7, Dt);
        Assert.True(player.Feet.Y > Flat.Top + 4, "jump swims up");
    }

    [Test]
    public static void HoldingJumpClimbsOutOfALevelPool()
    {
        foreach (int depth in new[] { 1, 2, 4 })
        {
            foreach (int rate in new[] { 20, 60 })
            {
                using var test = new TestWorld();
                GameWorldOptions options = test.Options();
                MaterialId water = test.Blocks.Set.Add("water", 0x3060C0, MaterialFlags.Fluid);
                using GameWorld world = GameWorld.Open(options);
                world.LoadArea(Start);
                for (int x = -2; x <= 2; x++)
                {
                    for (int z = -2; z <= 2; z++)
                    {
                        for (int y = 1; y <= depth; y++) world.Voxels.SetSpan(new Int3(x, Flat.Top - y, z), MaterialId.Air, water);
                    }
                }

                var player = new Player(world, Start.WithY(Flat.Top - depth));
                double top = 0;
                for (int i = 0; i < rate; i++)
                {
                    player.Step(new MoveInput(0, 0, 0, true), 4, 1.0 / rate);
                    top = Math.Max(top, player.Feet.Y);
                }

                Assert.True(top < Flat.Top, "no leaping out of open water");
                for (int i = 0; i < 5 * rate; i++) player.Step(Ahead with { Jump = true }, 4, 1.0 / rate);
                Assert.True(player.Feet.Z > 5 && player.Feet.Y >= Flat.Top - 1e-3, "depth " + depth + " rate " + rate + " " + player.Feet);
            }
        }
    }

    [Test]
    public static void UnloadedColumnIsAWallToSlideAlong()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files };
        MakeRegionFile(test, 200); // region (1, 0) starts at x = 128
        files.UnreadablePart = "r.1.0.";
        using GameWorld world = test.Open();
        var player = new Player(world, new Double3(126.5, Flat.Top, 20.5));
        Assert.False(world.IsColumnLoaded(8, 1));
        Settle(player);

        var toward = new MoveInput(1, 0, Math.PI / 4, false); // +X and +Z
        for (int i = 0; i < 120; i++) player.Step(in toward, 4, Dt);
        Assert.Near(128 - 0.3, player.Feet.X, 1e-3, "stopped at the border");
        Assert.Near(20.5 + 8 * Math.Sqrt(0.5), player.Feet.Z, 1e-3, "slid along it");
        Assert.True(player.OnGround);

        files.UnreadablePart = null;
        for (int i = 0; i < 200 && !world.IsColumnLoaded(8, 1); i++) world.Step(player.Feet);
        for (int i = 0; i < 60; i++) player.Step(in toward, 4, Dt);
        Assert.True(player.Feet.X > 130, "the wall is gone");
    }

    [Test]
    public static void BodyInAnUnloadedColumnHoldsStill()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files };
        MakeRegionFile(test, 200);
        files.UnreadablePart = "r.1.0.";
        using GameWorld world = test.Open();
        Double3 inside = new(127.9, Flat.Top + 5, 20.5); // only the edge of the body is over the border
        var player = new Player(world, inside);
        foreach (CharacterMode mode in new[] { CharacterMode.Walking, CharacterMode.Flying, CharacterMode.Noclip })
        {
            player.Mode = mode;
            for (int i = 0; i < 10; i++) player.Step(new MoveInput(-1, 1, 1, true), 5, Dt);
            Assert.Equal(inside, player.Feet);
        }

        player.Mode = CharacterMode.Walking;
        files.UnreadablePart = null;
        for (int i = 0; i < 200 && !world.IsColumnLoaded(8, 1); i++) world.Step(player.Feet);
        for (int i = 0; i < 120; i++) player.Step(default, 5, Dt);
        Assert.Near(Flat.Top, player.Feet.Y, 1e-3, "falls once the land is there");
    }

    [Test]
    public static void StandingPlayerDoesNotAllocate()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        var player = new Player(world, Start);
        world.Hosted.Simulation.Intents.Register<MoveInput>();
        using NoGcScope scope = NoGcScope.Enter();
        for (int i = 0; i < 200; i++) Tick();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Tick();
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        void Tick()
        {
            world.Submit(in Ahead, 3);
            world.Step(player.Feet);
            player.Step(default, 4, Dt);
        }
    }

    [Test]
    public static void WalkingPlayerDoesNotAllocate()
    {
        // Slopes, ledges, jumps and a chunk border, inside land that is already loaded.
        using var test = new TestWorld { Height = (x, z) => Flat.Top + (((x ^ z) & 7) == 0 ? 1 : 0) };
        using GameWorld world = GameWorld.Open(test.Options() with { AutosaveSeconds = 0 }); // starting a save allocates
        var player = new Player(world, Start.WithY(Flat.Top + 1), new PlayerSettings { StepHeight = 1 });
        int step = 0;
        double farthest = 0;
        using NoGcScope scope = NoGcScope.Enter();
        for (int i = 0; i < 1200; i++) Tick();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2400; i++) Tick();
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(farthest > 16, "walked only " + farthest);

        void Tick()
        {
            var input = new MoveInput(1, 0, step * (2 * Math.PI / 600), step % 90 == 0); // a circle in 10 s
            step++;
            world.Step(player.Feet);
            player.Step(in input, 7, Dt);
            farthest = Math.Max(farthest, (player.Feet - Start).Length);
        }
    }

    [Test]
    public static void SettingsAreChecked()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        Assert.Throws<ArgumentOutOfRangeException>(() => new Player(world, Start, new PlayerSettings { Width = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Player(world, Start, new PlayerSettings { MaxSpeed = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Player(world, Start, new PlayerSettings { Gravity = -1 }));
        var still = new Player(world, Start, new PlayerSettings { MaxSpeed = 0 });
        still.Step(in Ahead, 5, Dt);
        Assert.Equal(Start.Z, still.Feet.Z);
    }

    private static void WithPlayer(Func<int, int, int>? height, PlayerSettings? settings, Action<GameWorld, Player> body)
    {
        using var test = new TestWorld { Height = height };
        using GameWorld world = test.Open();
        body(world, new Player(world, Start, settings));
    }

    /// <summary>Lets the body touch the ground, so that the next step starts on it.</summary>
    private static void Settle(Player player)
    {
        for (int i = 0; i < 5; i++) player.Step(default, 0, Dt);
        Assert.True(player.OnGround);
    }

    private static double WalkOneSecond(Player player, MoveInput input, double speed)
    {
        player.Teleport(Start);
        for (int i = 0; i < 60; i++) player.Step(in input, speed, Dt);
        Double3 moved = player.Feet - Start;
        return Math.Sqrt(moved.X * moved.X + moved.Z * moved.Z);
    }

    /// <summary>Saves an edit at (x, 20), so that its region has a file.</summary>
    private static void MakeRegionFile(TestWorld test, int x)
    {
        using GameWorld world = test.Open();
        var cell = new Int3(x, Flat.Top - 1, 20);
        world.LoadArea(cell.ToDouble3());
        world.Voxels.Excavate(cell);
    }
}
