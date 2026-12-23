using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Physics.Collision;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Characters and bodies on smooth land.</summary>
public static class SlopeWalkTests
{
    private static CharacterController Walker(double speed = 4.3) => new(new CharacterSettings { WalkSpeed = speed });

    private static CharacterState At(SlopeLand land, double x, double z) => new() { Position = new Double3(x, land.Top(x, z), z), OnGround = true };

    private static double Off(SlopeLand land, Double3 feet) => feet.Y - land.Top(feet.X, feet.Z);

    /// <summary>10 km in all directions, at several speeds and step rates.</summary>
    [Test]
    public static void TenKilometresOverGentleLand()
    {
        var land = new SlopeLand((x, z) => SlopeLand.Hills(x, z, 2, 0.3));
        double worst = 0, walked = 0;
        int seed = 0;
        foreach ((double speed, double dt) in new[] { (4.3, 1 / 20.0), (4.3, 1 / 60.0), (12, 1 / 20.0), (40, 1 / 20.0) })
        {
            CharacterController body = Walker(speed);
            CharacterState state = At(land, 0.5, 0.5);
            for (double way = 0; way < 2500; way += speed * dt)
            {
                Double3 before = state.Position;
                land.Step(body, ref state, SlopeLand.Heading(Heading(seed, way)), dt);
                double off = Off(land, state.Position);
                worst = Math.Max(worst, Math.Abs(off));
                Assert.True(state.OnGround && Math.Abs(off) < 0.02, $"{off} m off at {state.Position}, speed {speed}");
                double moved = Math.Sqrt(Math.Pow(state.Position.X - before.X, 2) + Math.Pow(state.Position.Z - before.Z, 2));
                Assert.True(Math.Abs(moved - (speed * dt)) < 1e-6, $"moved {moved} at {before}, speed {speed}");
                walked += moved;
            }

            seed++;
        }

        Assert.True(walked > 9990, walked + " m");
        Assert.True(worst < 1e-3, worst + " m off");
    }

    /// <summary>Bends slowly, so that the way leads far away.</summary>
    private static double Heading(int seed, double way) => (seed * 90) + (Noise.Value2((ulong)(31 + seed), way / 60, 0.5) * 300);

    /// <summary>Cliffs, blocks, holes, jumps: never inside the land, never through it, and the same each time.</summary>
    [Test]
    public static void TenKilometresOverRoughLand()
    {
        (Double3 first, double way, int joined, int off) = Walk();
        (Double3 second, _, _, _) = Walk();
        Assert.True(first == second, "two runs differ");
        Assert.True(way > 7000 && joined > 2000 && off == 0, $"{way} m, {joined} steps on joined land, {off} of them not on it");

        static (Double3 End, double Way, int Joined, int Off) Walk()
        {
            var land = new SlopeLand((x, z) => SlopeLand.Hills(x, z, 4, 1.1));
            CharacterController body = Walker();
            CharacterState state = At(land, 0.5, 0.5);
            int joined = 0, off = 0;
            double way = 0;
            const double dt = 1 / 20.0;
            for (int i = 0; i < 46_500; i++)
            {
                if (i % 40 == 0)
                {
                    // An edit near the way.
                    ulong roll = Hash64.Mix(3, i);
                    int x = MathX.FloorToInt(state.Position.X) + (int)(roll % 9) - 4, z = MathX.FloorToInt(state.Position.Z) + (int)((roll >> 8) % 9) - 4;
                    if (Math.Abs(x - state.Position.X) > 2 || Math.Abs(z - state.Position.Z) > 2)
                    {
                        int y = MathX.FloorToInt(land.Top(x + 0.5, z + 0.5) - 1e-6);
                        if ((roll >> 16) % 2 == 0) land.World.SetBlock(new Int3(x, y + 1, z), land.Block);
                        else land.World.Excavate(new Int3(x, y, z));
                    }
                }

                Double3 before = state.Position;
                bool stood = state.OnGround;
                land.Step(body, ref state, SlopeLand.Heading(Heading(9, i * 4.3 * dt)), dt, jump: i % 7 == 0);
                double above = Off(land, state.Position);
                way += (state.Position - before).WithY(0).Length;
                Assert.True(above > -1e-6, $"{-above} m inside the land at {state.Position} in step {i}, from {before}");
                Assert.True(state.Position.Y - before.Y < 0.9, $"rose {state.Position.Y - before.Y} m in step {i} at {before}");
                if (i % 7 != 0 && stood && state.OnGround && land.IsJoined(state.Position.X, state.Position.Z) && land.IsJoined(before.X, before.Z))
                {
                    joined++;
                    if (above > 0.02 && !Held(land, state.Position)) off++;
                }
            }

            return (state.Position, way, joined, off);
        }

        // By a block or a ledge under the edge of the feet.
        static bool Held(SlopeLand land, Double3 feet)
        {
            var boxes = new List<Aabb>();
            land.Collision.CollectBoxes(new Aabb(feet - new Double3(0.3, 0.7, 0.3), feet + new Double3(0.3, 0, 0.3)), boxes);
            foreach (Aabb box in boxes)
            {
                if (Math.Abs(box.Max.Y - feet.Y) < 0.61 && !land.IsJoined(box.Min.X + 0.5, box.Min.Z + 0.5)) return true;
            }

            return false;
        }
    }

    /// <summary>A ramp of soil along x, 0.5 m per metre, between flat land.</summary>
    private static int Ramp(int x) => (int)((5 + (Math.Clamp(x, 0, 12) * 0.5)) * 256);

    private static BodyState Body(SlopeLand land, double x, double z) => new() { Feet = new Double3(x, land.Top(x, z), z), Grounded = true };

    [Test]
    public static void AMobGoesUpAndDownAtSpeed()
    {
        var land = new SlopeLand((x, z) => Ramp(x) - ((z & 1) * 60));
        foreach (double step in new[] { 0, 0.6 })
        {
            foreach (double speed in new[] { 0.5, 6, 25, 120 })
            {
                var mover = new BodyMover(new BodySettings(0.35, 1.2) { StepHeight = step }, land.Collision);
                foreach (int way in new[] { 1, -1 })
                {
                    BodyState body = Body(land, way > 0 ? -2 : 15, 0.7);
                    int steps = 0;
                    while (way > 0 ? body.Feet.X < 14 : body.Feet.X > -1)
                    {
                        body.Velocity = new Double3(way * speed, body.Velocity.Y, 0.05);
                        mover.Step(ref body, 0.05);
                        Assert.True(body.Grounded && !body.HitWall && Math.Abs(Off(land, body.Feet)) < 1e-5, $"{Off(land, body.Feet)} at {body.Feet}, speed {speed}, step {step}");
                        Assert.True(++steps < 1000);
                    }

                    Assert.True(Math.Abs(steps - (16 / (speed * 0.05))) <= 1, steps + " steps");
                }
            }
        }
    }

    [Test]
    public static void AnItemStaysWhereItLands()
    {
        var land = new SlopeLand((x, z) => Ramp(x));
        var mover = new BodyMover(new BodySettings(0.125, 0.25) { StepHeight = 0, GroundFriction = 8 }, land.Collision);
        var item = new BodyState { Feet = new Double3(2.5, 14, 0.5), Velocity = new Double3(3, 4, 0.3) };
        for (int i = 0; i < 200; i++)
        {
            mover.Step(ref item, 0.05);
            Assert.True(Off(land, item.Feet) > -1e-9);
        }

        Double3 rest = item.Feet;
        for (int i = 0; i < 200; i++) mover.Step(ref item, 0.05);
        Assert.True(item.Grounded && (item.Feet - rest).Length < 1e-5 && Math.Abs(Off(land, rest)) < 1e-6, $"{item.Feet}, {rest}");
    }

    [Test]
    public static void FromSlopeToBlockAndBack()
    {
        // Slope up to x = 6, stone level with its end from there, one block on the stone, slope down again.
        var land = new SlopeLand((x, z) => x < 6 ? Ramp(x) : Ramp(Math.Max(0, 14 - x)));
        for (int z = -2; z <= 2; z++)
        {
            for (int x = 6; x < 9; x++) land.World.SetBlock(new Int3(x, 8, z), land.Block);
        }

        CharacterController body = Walker();
        foreach (int way in new[] { 1, -1 })
        {
            CharacterState state = At(land, way > 0 ? 0.5 : 13.5, 0.5);
            double last = state.Position.Y;
            int still = 0;
            for (int i = 0; i < 400 && (way > 0 ? state.Position.X < 13 : state.Position.X > 1); i++)
            {
                bool jump = state.OnGround && still > 2;
                Double3 before = state.Position;
                land.Step(body, ref state, new Double3(way, 0, 0), 1 / 60.0, jump);
                still = Math.Abs(state.Position.X - before.X) < 1e-3 ? still + 1 : 0;
                Assert.True(Off(land, state.Position) > -1e-6, $"in the land at {state.Position}");
                last = state.Position.Y;
            }

            Assert.True(way > 0 ? state.Position.X >= 13 : state.Position.X <= 1, $"stopped at {state.Position}");
        }
    }

    /// <summary>Each cell is 0.9 m above the one before it on both axes, so 1.8 m above the one at the diagonal.</summary>
    [Test]
    public static void ASteepHillHasNoSteps()
    {
        var land = new SlopeLand((x, z) => 256 + (Math.Clamp(x + z, 0, 60) * 230));
        CharacterController body = new(new CharacterSettings { WalkSpeed = 4.3, StepHeight = 0 });
        foreach (Double3 way in new[] { new Double3(1, 0, 0), new Double3(0, 0, 1), new Double3(0.7, 0, 0.7), new Double3(0.9, 0, -0.4) })
        {
            CharacterState state = At(land, 8.3, 8.6);
            foreach (int turn in new[] { 1, -1 })
            {
                for (int i = 0; i < 120; i++)
                {
                    Double3 before = state.Position;
                    land.Step(body, ref state, way * turn, 1 / 60.0);
                    Assert.True(state.OnGround && Math.Abs(Off(land, state.Position)) < 0.02, $"{Off(land, state.Position)} m off at {state.Position}, way {way}");
                    Assert.True((state.Position - before).WithY(0).Length > 0.05, $"stuck at {state.Position}, way {way}");
                }
            }
        }
    }

    [Test]
    public static void ALedgeOnASlopeIsAStepOrAWall()
    {
        foreach ((int rise, bool passes) in new[] { (300, false), (257, false) })
        {
            // Two gentle slopes that end at each other with a cliff.
            var land = new SlopeLand((x, z) => (5 * 256) + (x * 40) + (x >= 4 ? rise : 0));
            CharacterController body = Walker();
            CharacterState state = At(land, 0.5, 0.5);
            for (int i = 0; i < 200; i++) land.Step(body, ref state, new Double3(1, 0, 0), 1 / 60.0);
            Assert.Equal(passes, state.Position.X > 5, $"{rise}: {state.Position}");
            Assert.True(Math.Abs(state.Position.X - 3.7) < 1e-3 && Math.Abs(Off(land, state.Position)) < 1e-5, $"{state.Position}");
        }
    }

    [Test]
    public static void AlongTheEdgeOfACliff()
    {
        // High land where x < 4, rising along z; low land beside it that meets the high one at z = 20.
        var land = new SlopeLand((x, z) => x < 4 ? 2560 + (z * 40) : 2560 + (z * 40) - (Math.Max(0, 20 - z) * 60));
        foreach (double x in new[] { 3.9, 4.0, 4.1, 4.25 })
        {
            // Above: the feet still overlap the edge.
            CharacterState state = At(land, x, 0.5);
            state.Position = state.Position.WithY(land.Top(3.9999, 0.5));
            CharacterController body = Walker();
            for (int i = 0; i < 180; i++)
            {
                Double3 before = state.Position;
                land.Step(body, ref state, new Double3(0, 0, 1), 1 / 60.0);
                double edge = land.Top(3.999999, state.Position.Z);
                Assert.True(state.OnGround && Math.Abs(state.Position.Y - edge) < 0.16, $"edge {edge}, {state.Position}, x {x}");
                Assert.True(Math.Abs(state.Position.Z - before.Z - (4.3 / 60)) < 1e-6);
            }
        }

        // Below: along the wall, pressing against it.
        CharacterState below = At(land, 4.31, 0.5);
        CharacterController walker = Walker();
        for (int i = 0; i < 400; i++)
        {
            Double3 before = below.Position;
            land.Step(walker, ref below, new Double3(-0.5, 0, 0.8), 1 / 60.0);
            Assert.True(Off(land, below.Position) > -1e-6 && below.Position.Y - before.Y < 0.62, $"{Off(land, below.Position)} at {below.Position}, before {before}");
            Assert.True(below.Position.Z > before.Z + 0.05, $"stuck at {below.Position}");
        }
    }

    [Test]
    public static void ALowCeilingOverASlopeStopsTheWalk()
    {
        var land = new SlopeLand((x, z) => Ramp(x));
        CharacterState state = At(land, 0.5, 0.5);
        for (int x = 0; x < 8; x++)
        {
            for (int z = -3; z <= 3; z++) land.World.SetBlock(new Int3(x, 9, z), land.Block);
        }

        // 1.8 m of body under a ceiling at 9: the land may be 7.2 high, which it is near x = 4.
        CharacterController body = Walker();
        for (int i = 0; i < 200; i++)
        {
            land.Step(body, ref state, new Double3(1, 0, 0), 1 / 60.0);
            Assert.True(land.Collision.TryGround(MathX.FloorToInt(state.Position.X), 0, state.Position.Y, 2, out GroundTop top));
            double off = state.Position.Y - top.HeightAt(state.Position.X, state.Position.Z);
            Assert.True(state.OnGround && Math.Abs(off) < 1e-5 && state.Position.Y + 1.8 <= 9, $"{state.OnGround} {off} {state.Position}");
        }

        Assert.True(state.Position.Y > 7.1 && Math.Abs(state.Velocity.X) < 1e-9, $"{state.Position}");
        double z0 = state.Position.Z;
        for (int i = 0; i < 20; i++) land.Step(body, ref state, new Double3(0.7, 0, 0.7), 1 / 60.0);
        Assert.True(state.Position.Z > z0 + 0.9, "it slides along");
        for (int i = 0; i < 60; i++) land.Step(body, ref state, new Double3(-1, 0, 0), 1 / 60.0, jump: i == 5);
        Assert.True(state.Position.X < 1, "it goes back");
    }

    [Test]
    public static void ABodyPutIntoTheLandComesOut()
    {
        var land = new SlopeLand((x, z) => Ramp(x));
        CharacterController body = Walker();
        var mover = new BodyMover(new BodySettings(0.3, 1), land.Collision);
        for (int i = 0; i < 60; i++)
        {
            double x = 0.1 + (i * 0.2), deep = i % 6 * 0.5;
            CharacterState state = new() { Position = new Double3(x, land.Top(x, 0.5) - deep, 0.5) };
            land.Step(body, ref state, default, 1 / 60.0);
            Assert.True(state.OnGround && Math.Abs(Off(land, state.Position)) < 1e-5, $"{state.Position}, {deep} deep");
            BodyState mob = new() { Feet = new Double3(x, land.Top(x, 0.5) - deep, 0.5) };
            mover.Step(ref mob, 0.05);
            Assert.True(mob.Grounded && Math.Abs(Off(land, mob.Feet)) < 1e-5, $"mob {mob.Feet}, {deep} deep");
        }
    }

    [Test]
    public static void TheLandMovesUnderAStandingBody()
    {
        var land = new SlopeLand((x, z) => Ramp(x));
        CharacterController body = Walker();
        var mover = new BodyMover(new BodySettings(0.3, 1), land.Collision);
        CharacterState state = At(land, 5.4, 0.6);
        BodyState mob = Body(land, 5.4, 0.6);
        for (int i = 0; i < 300; i++)
        {
            if (i % 10 == 0)
            {
                ulong roll = Hash64.Mix(8, i);
                int x = 4 + (int)(roll % 3), z = (int)((roll >> 4) % 3) - 1;
                Assert.True(land.World.TryGetSurface(x, z, out Fixed top, out _));
                land.World.SetSurface(x, z, new Fixed(Math.Clamp(top.Raw + (int)((roll >> 8) % 300) - 150, 1300, 2300)), land.Soil);
            }

            land.Step(body, ref state, default, 1 / 60.0);
            mover.Step(ref mob, 0.05);
            Assert.True(Off(land, state.Position) > -1e-6 && Off(land, mob.Feet) > -1e-6, $"step {i}: {Off(land, state.Position)}, {Off(land, mob.Feet)}");
        }

        for (int i = 0; i < 60; i++) land.Step(body, ref state, default, 1 / 60.0);
        Assert.True(state.OnGround && Off(land, state.Position) < 1.1);
    }

    [Test]
    public static void FlyingAndSwimmingBodiesStayAboveTheSlope()
    {
        var land = new SlopeLand((x, z) => SlopeLand.Hills(x, z, 2, 0.3));
        CharacterController body = Walker();
        var state = new CharacterState { Position = new Double3(0.5, 6, 0.5), Mode = CharacterMode.Flying };
        for (int i = 0; i < 2000; i++)
        {
            land.Step(body, ref state, new Double3(0.8, -0.4, 0.3), 1 / 20.0);
            Assert.True(Off(land, state.Position) > -1e-9, $"{Off(land, state.Position)} at {state.Position}");
        }
    }
}
