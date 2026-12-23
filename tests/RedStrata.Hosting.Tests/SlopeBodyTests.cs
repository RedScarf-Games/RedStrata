using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Bodies;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Hosting.Tests;

/// <summary>Rigid bodies on smooth land.</summary>
public static class SlopeBodyTests
{
    private const double Dt = 1 / 60.0;

    private static BodyHandle Drop(PhysicsWorld physics, SlopeLand land, double x, double z, double above, BodyShape shape = BodyShape.Box, double friction = 0.8, Double3 velocity = default)
    {
        const double half = 0.3;
        var desc = new BodyDesc { Shape = shape, HalfExtents = new Double3(half, half, half), Radius = half, Friction = friction, Position = new Double3(x, land.Top(x, z) + half + above, z) };
        BodyHandle body = physics.CreateBody(desc);
        physics.SetVelocity(body, velocity);
        return body;
    }

    private static double Off(PhysicsWorld physics, SlopeLand land, BodyHandle body)
    {
        Double3 p = physics.GetPosition(body);
        return p.Y - 0.3 - land.Top(p.X, p.Z);
    }

    [Test]
    public static void ABodyRestsOnASlope()
    {
        var land = new SlopeLand((x, z) => 2560 + (x * 100) + (z * 30)); // 22 degrees
        var physics = new PhysicsWorld(land.Collision);
        for (int i = 0; i < 40; i++)
        {
            BodyHandle body = Drop(physics, land, 1 + (i * 0.37), 1 + (i * 2.13), i % 4 * 0.4, i % 2 == 0 ? BodyShape.Box : BodyShape.Sphere);
            int steps = 0;
            while (!physics.IsSleeping(body)) Assert.True(++steps < 200 && Step(physics), $"body {i} does not sleep, at {physics.GetPosition(body)}");
            Assert.True(Math.Abs(Off(physics, land, body)) < 1e-4, $"body {i}: {Off(physics, land, body)}");
        }

        static bool Step(PhysicsWorld physics)
        {
            physics.Step(Dt);
            return true;
        }
    }

    [Test]
    public static void ABodyWithLittleFrictionSlidesDownAndStaysOnTheLand()
    {
        var land = new SlopeLand((x, z) => 2560 + (Math.Clamp(x, -30, 60) * 128));
        var physics = new PhysicsWorld(land.Collision);
        BodyHandle body = Drop(physics, land, 20, 0.5, 0, friction: 0.1);
        double fastest = 0;
        for (int i = 0; i < 600; i++)
        {
            physics.Step(Dt);
            fastest = Math.Max(fastest, physics.GetVelocity(body).Length);
            Assert.True(Off(physics, land, body) > -1e-6 && Off(physics, land, body) < 0.7, $"{Off(physics, land, body)} in step {i}, {physics.GetPosition(body)} {physics.GetVelocity(body)}");
        }

        Assert.True(physics.GetPosition(body).X < -20 && fastest > 10, $"{physics.GetPosition(body)}, {fastest} m/s");
    }

    /// <summary>A flat top can lie in the cell above the one that has it. The corners of this column are at 319/256 m.</summary>
    [Test]
    public static void BodiesStandInAPitWhoseTopIsInTheCellAbove()
    {
        const int Level = 5 * 256;
        var land = new SlopeLand((x, z) => Level + (x == 0 && z == 0 ? 128 : 383));
        double top = land.Top(0.5, 0.5);
        Assert.Equal(5 + (319 / 256.0), top);
        var boxes = new List<Aabb>();
        land.World.CollectCollisionBoxes(new Aabb(new Double3(0.2, 6.1, 0.2), new Double3(0.8, 7, 0.8)), boxes);
        Assert.True(boxes.Count == 1 && boxes[0].Max.Y == top, boxes.Count + " boxes");

        var controller = new CharacterController(new CharacterSettings());
        var state = new CharacterState { Position = new Double3(0.5, top, 0.5) };
        for (int i = 0; i < 100; i++)
        {
            land.Step(controller, ref state, default, Dt);
            Assert.True(state.OnGround && Math.Abs(state.Position.Y - top) < 1e-6, $"step {i}: {state.OnGround} {state.Position.Y - top}");
        }

        var physics = new PhysicsWorld(land.Collision);
        BodyHandle body = Drop(physics, land, 0.5, 0.5, 0);
        for (int i = 0; i < 200; i++)
        {
            physics.Step(Dt);
            Assert.True(Math.Abs(Off(physics, land, body)) < 0.01, $"{Off(physics, land, body)} in step {i}");
        }

        Assert.True(physics.IsSleeping(body));
    }

    [Test]
    public static void ThrownBodiesNeverEndInTheLand()
    {
        var land = new SlopeLand((x, z) => SlopeLand.Hills(x, z, 4, 1.1));
        ulong first = Run(), second = Run();
        Assert.Equal(first, second);

        ulong Run()
        {
            var physics = new PhysicsWorld(land.Collision);
            var bodies = new BodyHandle[60];
            for (int i = 0; i < bodies.Length; i++)
            {
                double turn = i * 0.7;
                bodies[i] = Drop(physics, land, i % 10 * 6, i / 10 * 6, 1.5, i % 2 == 0 ? BodyShape.Box : BodyShape.Sphere, 0.5,
                    new Double3(DetMath.Cos(turn) * 12, 4, DetMath.Sin(turn) * 12));
            }

            ulong hash = 0;
            for (int step = 0; step < 900; step++)
            {
                physics.Step(Dt);
                foreach (BodyHandle body in bodies)
                {
                    // Beside a cliff the middle can be in it for a step after a fast hit.
                    Assert.True(Off(physics, land, body) > (step < 600 ? -2.5 : -1e-3), $"{Off(physics, land, body)} at {physics.GetPosition(body)}, step {step}, speed {physics.GetVelocity(body)}");
                    hash = Hash64.Mix(hash, BitConverter.DoubleToInt64Bits(physics.GetPosition(body).Y));
                }
            }

            return hash;
        }
    }

    [Test]
    public static void ASlopeEditedUnderASleeperWakesIt()
    {
        var land = new SlopeLand((x, z) => 2560 + (x * 60));
        var physics = new PhysicsWorld(land.Collision);
        BodyHandle body = Drop(physics, land, 4.5, 4.5, 0);
        foreach (int change in new[] { -150, 200, -90, 60 })
        {
            for (int i = 0; i < 200 && !physics.IsSleeping(body); i++) physics.Step(Dt);
            Assert.True(physics.IsSleeping(body));

            // A column beside it, which has two corners in common with the one under the body.
            Double3 at = physics.GetPosition(body);
            var column = new Int3(MathX.FloorToInt(at.X) + 1, 0, MathX.FloorToInt(at.Z));
            Assert.True(land.World.TryGetSurface(column.X, column.Z, out Fixed top, out _));
            land.World.SetSurface(column.X, column.Z, new Fixed(top.Raw + change), land.Soil);
            physics.NotifyChanged(Aabb.Cell(new Int3(column.X, top.Raw >> Fixed.Shift, column.Z)).Expand(1)); // as HostedWorld does
            for (int i = 0; i < 200; i++) physics.Step(Dt);
            Assert.True(Math.Abs(Off(physics, land, body)) < 1e-4, $"{Off(physics, land, body)} after {change}");
            Assert.True((physics.GetPosition(body) - at).Length > 0.02, $"after {change}: {at} to {physics.GetPosition(body)}, {top.Raw}, column {column}");
        }
    }
}
