using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Testing;

namespace RedStrata.Physics.Tests;

public sealed class CharacterTests
{
    private static readonly Aabb Floor = new Aabb(new Double3(-50, -1, -50), new Double3(50, 0, 50));

    private static Aabb Step(double top, double x0, double x1) =>
        new Aabb(new Double3(x0, 0, -20), new Double3(x1, top, 20));

    private static void Run(CharacterController c, ref CharacterState s, CharacterInput input, double seconds,
        ICollisionSource src, List<Aabb> scratch, double dt = 1.0 / 60.0)
    {
        int n = (int)Math.Round(seconds / dt);
        for (int i = 0; i < n; i++) c.Step(ref s, in input, dt, src, null, scratch);
    }

    [Test]
    public void LandsOnFloorAndIsGrounded()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 3, 0));
        var scratch = new List<Aabb>();
        Run(c, ref s, new CharacterInput(new Double3(0, 0, 0), false), 2, new BoxSource(Floor), scratch);
        Assert.Near(0, s.Position.Y, 1e-6, "feet should rest on the floor top");
        Assert.True(s.OnGround, "should be grounded");
    }

    [Test]
    public void LandsOnHalfMetreTop()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 2, 0));
        var scratch = new List<Aabb>();
        Run(c, ref s, new CharacterInput(new Double3(0, 0, 0), false), 2, new BoxSource(new Aabb(new Double3(-5, -1, -5), new Double3(5, 0.5, 5))), scratch);
        Assert.Near(0.5, s.Position.Y, 1e-6, "feet should rest on the 0.5 m top");
    }

    [Test]
    public void WallBlocksHorizontalMove()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 0, 0));
        var scratch = new List<Aabb>();
        var src = new BoxSource(Floor, new Aabb(new Double3(2, 0, -5), new Double3(3, 3, 5)));
        Run(c, ref s, new CharacterInput(new Double3(1, 0, 0), false), 3, src, scratch);
        Assert.True(s.Position.X + 0.3 <= 2 + 1e-6, "character must stay west of the wall");
    }

    [Test]
    public void StepUpHalfMetreSucceeds()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(-2, 0, 0));
        var scratch = new List<Aabb>();
        var src = new BoxSource(Floor, Step(0.5, 0, 20));
        Run(c, ref s, new CharacterInput(new Double3(1, 0, 0), false), 2, src, scratch);
        Assert.True(s.Position.X > 0.5, "character should pass the step");
        Assert.Near(0.5, s.Position.Y, 1e-6, "character should stand on the step");
    }

    [Test]
    public void StepUpOneMetreBlocks()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(-2, 0, 0));
        var scratch = new List<Aabb>();
        var src = new BoxSource(Floor, Step(1.0, 0, 20));
        Run(c, ref s, new CharacterInput(new Double3(1, 0, 0), false), 2, src, scratch);
        Assert.True(s.Position.X + 0.3 <= 0 + 1e-6, "1 m step must block");
        Assert.Near(0, s.Position.Y, 1e-6, "character must remain on the floor");
    }

    [Test]
    public void WalkingOffHalfMetreStepSnapsDown()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 0.5, 0)) { OnGround = true };
        var scratch = new List<Aabb>();
        var src = new BoxSource(Floor, Step(0.5, -20, 0));
        Run(c, ref s, new CharacterInput(new Double3(1, 0, 0), false), 1, src, scratch);
        Assert.Near(0, s.Position.Y, 1e-6, "ground snap should lower the character onto the floor");
    }

    [Test]
    public void NoTunnellingAtHighSpeed()
    {
        var settings = new CharacterSettings { FlySpeed = 200 };
        var c = new CharacterController(settings);
        var s = new CharacterState(new Double3(0, 0, 0), CharacterMode.Flying);
        var scratch = new List<Aabb>();
        var wall = new Aabb(new Double3(20, -10, -10), new Double3(20.2, 10, 10));
        var src = new BoxSource(wall);
        Run(c, ref s, new CharacterInput(new Double3(1, 0, 0), false), 1, src, scratch, 1.0 / 240.0);
        Assert.True(s.Position.X + 0.3 <= 20 + 1e-6, "character must not pass the thin wall");
    }

    [Test]
    public void JumpApexMatchesVelocitySquaredOverTwoG()
    {
        var settings = new CharacterSettings();
        var c = new CharacterController(settings);
        var s = new CharacterState(new Double3(0, 0, 0));
        var scratch = new List<Aabb>();
        var src = new BoxSource(Floor);
        Run(c, ref s, new CharacterInput(new Double3(0, 0, 0), false), 0.5, src, scratch);
        Assert.True(s.OnGround, "must start grounded");
        c.Step(ref s, new CharacterInput(new Double3(0, 0, 0), true), 1.0 / 240.0, src, null, scratch);

        double apex = 0;
        for (int i = 0; i < 240 * 3; i++)
        {
            c.Step(ref s, new CharacterInput(new Double3(0, 0, 0), false), 1.0 / 240.0, src, null, scratch);
            if (s.Position.Y > apex) apex = s.Position.Y;
            if (s.OnGround && i > 10) break;
        }
        double expected = settings.JumpSpeed * settings.JumpSpeed / (2 * settings.Gravity);
        Assert.Near(expected, apex, 0.02, "jump apex should be v^2/2g");
    }

    [Test]
    public void JumpAndFallDoNotDependOnTheStepRate()
    {
        var settings = new CharacterSettings { Gravity = 20, JumpSpeed = 7 };
        var c = new CharacterController(settings);
        var scratch = new List<Aabb>();
        var src = new BoxSource(Floor);
        var stand = new CharacterInput(new Double3(0, 0, 0), false);
        foreach (int rate in new[] { 20, 30, 60, 144 })
        {
            double dt = 1.0 / rate;
            var s = new CharacterState(new Double3(0, 0, 0));
            Run(c, ref s, stand, 0.5, src, scratch, dt);
            Assert.True(s.OnGround, "must start grounded");
            double ground = s.Position.Y;
            double apex = 0;
            int steps = 0;
            do
            {
                c.Step(ref s, new CharacterInput(new Double3(0, 0, 0), steps == 0), dt, src, null, scratch);
                apex = Math.Max(apex, s.Position.Y);
                steps++;
            }
            while (!s.OnGround && steps < 10 * rate);
            Assert.Near(7.0 * 7.0 / (2 * 20), apex, 0.01, "apex at " + rate);
            Assert.Near(2 * 7.0 / 20, steps * dt, dt + 1e-9, "air time at " + rate);
            Assert.Near(ground, s.Position.Y, 1e-6, "lands where it started");
            Assert.Equal(0.0, s.Velocity.Y);

            s = new CharacterState(new Double3(0, 100, 0));
            Run(c, ref s, stand, 2, src, scratch, dt);
            Assert.Near(100 - 0.5 * 20 * 4, s.Position.Y, 1e-9, "fall at " + rate);
            Assert.Near(-40, s.Velocity.Y, 1e-9);
        }
    }

    [Test]
    public void SwimmingDampsFallSpeed()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 5, 0));
        var scratch = new List<Aabb>();
        var fluid = new BoxFluidSource(new Aabb(new Double3(-50, -50, -50), new Double3(50, 10, 50)), 1.0);
        for (int i = 0; i < 600; i++)
        {
            c.Step(ref s, new CharacterInput(new Double3(0, 0, 0), false), 1.0 / 60.0, EmptyCollisionSource.Instance, fluid, scratch);
        }
        Assert.True(s.InFluid, "character should be in fluid");
        Assert.True(Math.Abs(s.Velocity.Y) < 0.5, "swimming should settle to a low drift speed");
    }

    [Test]
    public void DeterministicOver10kSteps()
    {
        var src = new BoxSource(Floor, Step(0.5, 3, 6));
        var a = Simulate(src);
        var b = Simulate(src);
        Assert.Equal(BitConverter.DoubleToInt64Bits(a.X), BitConverter.DoubleToInt64Bits(b.X));
        Assert.Equal(BitConverter.DoubleToInt64Bits(a.Y), BitConverter.DoubleToInt64Bits(b.Y));
        Assert.Equal(BitConverter.DoubleToInt64Bits(a.Z), BitConverter.DoubleToInt64Bits(b.Z));
    }

    private static Double3 Simulate(ICollisionSource src)
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 2, 0));
        var scratch = new List<Aabb>(16);
        for (int i = 0; i < 10000; i++)
        {
            var move = new Double3(DetMath.Sin(i * 0.01), 0, DetMath.Cos(i * 0.013) * 0.5);
            c.Step(ref s, new CharacterInput(move, i % 97 == 0), 1.0 / 60.0, src, null, scratch);
        }
        return s.Position;
    }

    [Test]
    public void StepDoesNotAllocate()
    {
        var c = new CharacterController(new CharacterSettings());
        var s = new CharacterState(new Double3(0, 2, 0));
        var scratch = new List<Aabb>(64);
        var src = new BoxSource(Floor, Step(0.5, 3, 6));
        var input = new CharacterInput(new Double3(1, 0, 0), false);
        using NoGcScope noGc = NoGcScope.Enter();
        for (int i = 0; i < 100; i++) c.Step(ref s, in input, 1.0 / 60.0, src, null, scratch);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) c.Step(ref s, in input, 1.0 / 60.0, src, null, scratch);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before, "Step should not allocate per call");
    }
}
