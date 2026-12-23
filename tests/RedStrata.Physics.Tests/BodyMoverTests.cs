using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Testing;

namespace RedStrata.Physics.Tests;

public static class BodyMoverTests
{
    private static readonly Aabb Floor = new(new Double3(-500, -1, -500), new Double3(500, 0, 500));
    private static readonly BodySettings Mob = new(0.4, 1.6);
    private static readonly BodySettings Item = new(0.125, 0.25) { StepHeight = 0, GroundFriction = 4 };

    private static Aabb Block(double x0, double y0, double x1, double y1) => new(new Double3(x0, y0, -5), new Double3(x1, y1, 5));

    private static BodyState At(double x, double y, double vx = 0, double vy = 0, bool grounded = false) =>
        new() { Feet = new Double3(x, y, 0), Velocity = new Double3(vx, vy, 0), Grounded = grounded };

    private static void Run(BodyMover mover, ref BodyState body, double seconds, int rate = 60)
    {
        for (int i = 0; i < (int)Math.Round(seconds * rate); i++) mover.Step(ref body, 1.0 / rate);
    }

    [Test]
    public static void FallsAndStands()
    {
        var mover = new BodyMover(Mob, new BoxSource(Floor));
        BodyState body = At(0, 3);
        mover.Step(ref body, 0.05);
        Assert.False(body.Grounded);
        Assert.Near(3 - 0.5 * 20 * 0.05 * 0.05, body.Feet.Y, 1e-12);
        Run(mover, ref body, 2);
        Assert.True(body.Grounded);
        Assert.False(body.HitWall);
        Assert.Near(0, body.Feet.Y, 1e-6);
        Assert.Equal(0.0, body.Velocity.Y);
    }

    /// <summary>Falling, with the speed limit reached on the way, and jumping.</summary>
    [Test]
    public static void HeightsDoNotDependOnTheStepRate()
    {
        foreach (int rate in new[] { 20, 30, 60, 144 })
        {
            var mover = new BodyMover(Mob with { MaxFallSpeed = 15 }, new BoxSource());
            BodyState body = At(0, 100);
            Run(mover, ref body, 2, rate);
            Assert.Near(100 - 15 * 15 / 40.0 - 15 * (2 - 0.75), body.Feet.Y, 1e-9, "rate " + rate);
            Assert.Equal(-15.0, body.Velocity.Y);

            var ground = new BodyMover(Mob, new BoxSource(Floor));
            BodyState jumper = At(0, 0);
            Run(ground, ref jumper, 0.5, rate);
            Assert.True(jumper.Grounded);
            jumper.Velocity = jumper.Velocity.WithY(7);
            double top = 0;
            for (int i = 0; i < rate; i++)
            {
                ground.Step(ref jumper, 1.0 / rate);
                top = Math.Max(top, jumper.Feet.Y);
            }

            Assert.Near(49 / 40.0, top, 0.01, "rate " + rate);
            Assert.True(jumper.Grounded);
        }
    }

    [Test]
    public static void StepsUpButReportsAWall()
    {
        var mover = new BodyMover(Mob with { StepHeight = 1 }, new BoxSource(Floor, Block(2, 0, 5, 1), Block(5, 0, 6, 3)));
        BodyState body = At(0, 0, grounded: true);
        bool walled = false;
        for (int i = 0; i < 180; i++)
        {
            body.Velocity = new Double3(3, body.Velocity.Y, 0);
            mover.Step(ref body, 1 / 60.0);
            Assert.True(body.Grounded, "step " + i);
            if (body.Feet.X < 4) Assert.False(body.HitWall, "step " + i);
            walled |= body.HitWall;
        }

        Assert.True(walled);
        Assert.Near(1, body.Feet.Y, 1e-5);
        Assert.Near(4.6, body.Feet.X, 1e-5);
        Assert.Equal(0.0, body.Velocity.X);

        var item = new BodyMover(Item, new BoxSource(Floor, Block(2, 0, 5, 0.1)));
        BodyState dropped = At(1.5, 0, vx: 20, grounded: true);
        item.Step(ref dropped, 0.1);
        Assert.True(dropped.HitWall, "an item climbs nothing");
    }

    [Test]
    public static void FollowsALedgeDownButJumpsOffIt()
    {
        var source = new BoxSource(Floor, Block(-5, 0, 0, 0.5));
        var mover = new BodyMover(Mob, source);
        BodyState body = At(-0.5, 0.5, grounded: true);
        for (int i = 0; i < 60; i++)
        {
            body.Velocity = new Double3(3, body.Velocity.Y, 0);
            mover.Step(ref body, 1 / 60.0);
            Assert.True(body.Grounded, "step " + i);
        }

        Assert.Near(0, body.Feet.Y, 1e-5);

        BodyState jumper = At(-0.5, 0.5, vy: 0.1, grounded: true); // slower than one step of gravity
        mover.Step(ref jumper, 1 / 20.0);
        BodyState flat = At(-0.5, 0.5 + 1e-3, vy: 0.1);
        mover.Step(ref flat, 1 / 20.0);
        Assert.Equal(flat.Grounded, jumper.Grounded);
    }

    [Test]
    public static void FloatsToTheSurfaceOrSinks()
    {
        var water = new BoxFluidSource(new Aabb(new Double3(-50, -50, -50), new Double3(50, 10, 50)), 1000);
        var mover = new BodyMover(Mob, new BoxSource(), water);
        BodyState body = At(0, 0, vy: -10);
        Run(mover, ref body, 3);
        Assert.True(body.InFluid);
        Assert.Near(0.7, body.Velocity.Y, 0.01);
        Run(mover, ref body, 30);
        Assert.Near(10, body.Feet.Y + 0.8, 0.3, "the middle of the body stays at the surface");

        var stone = new BodyMover(Mob with { FloatSpeed = -2 }, new BoxSource(Block(-5, -9, 5, -8)), water);
        BodyState sinker = At(0, 0);
        Run(stone, ref sinker, 6);
        Assert.Near(-8, sinker.Feet.Y, 1e-5);
        Assert.True(sinker.Grounded);
    }

    [Test]
    public static void DragAndFrictionDoNotDependOnTheStepRate()
    {
        var water = new BoxFluidSource(new Aabb(new Double3(-90, -90, -90), new Double3(90, 90, 90)), 1000);
        foreach (bool wet in new[] { true, false })
        {
            double Way(int rate)
            {
                var mover = wet ? new BodyMover(Mob, new BoxSource(), water) : new BodyMover(Item, new BoxSource(Floor));
                BodyState body = At(0, 0, vx: 8, grounded: true);
                Run(mover, ref body, 0.6, rate);
                Assert.True(body.Velocity.X > 0.1 && body.Velocity.X < 3);
                return body.Feet.X;
            }

            double coarse = Way(20);
            Assert.Near(coarse, Way(60), coarse * 0.05);
            Assert.Near(coarse, Way(60), 1e-6, "exact in open space");
        }
    }

    [Test]
    public static void LeavesSolidCells()
    {
        var mover = new BodyMover(Mob, new BoxSource(Floor, Block(-1, 0, 1, 3), Block(-1, 4, 1, 5)));
        BodyState body = At(0, 0, vy: -3);
        mover.Step(ref body, 1 / 60.0);
        Assert.Near(5, body.Feet.Y, 1e-6, "one free metre is not enough for the body");
        Assert.True(body.Grounded);

        var deep = new BodyMover(Mob, new BoxSource(Block(-1, -1, 1, 9)));
        BodyState buried = At(0, 0, vx: 1);
        deep.Step(ref buried, 1 / 60.0);
        Assert.Equal(new Double3(0, 0, 0), buried.Feet);
        Assert.Equal(1.0, buried.Velocity.X);
    }

    /// <summary>Resting against walls and under a ceiling is contact, not being inside, even with rounding far from the origin.</summary>
    [Test]
    public static void ContactIsNotInside()
    {
        foreach (double far in new[] { 0, 1e6 + 0.1 })
        {
            Aabb At3(double x0, double y0, double x1, double y1) => new(new Double3(far + x0, y0, -5), new Double3(far + x1, y1, 5));
            var source = new BoxSource(At3(-3, -1, 3, 0), At3(0.4, 0, 1, 9), At3(-1, 0, -0.4, 9), At3(-3, 1.6, 3, 2));
            var mover = new BodyMover(Mob, source);
            BodyState body = At(far, 0, grounded: true);
            for (int i = 0; i < 30; i++)
            {
                body.Velocity = new Double3(i % 2 == 0 ? 5 : -5, 0, 0);
                mover.Step(ref body, 1 / 60.0);
                Assert.Near(0, body.Feet.Y, 1e-6);
                Assert.Near(far, body.Feet.X, 1e-5);
            }
        }
    }

    [Test]
    public static void DoesNotTunnel()
    {
        var mover = new BodyMover(Item, new BoxSource(Block(-90, -0.1, 90, 0), Block(10, 0, 10.05, 50)));
        for (double height = 1; height < 8; height += 0.37)
        {
            BodyState faller = At(0, height, vy: -40);
            for (int i = 0; i < 5; i++) mover.Step(ref faller, 0.1);
            Assert.Near(0, faller.Feet.Y, 1e-6, "from " + height);

            BodyState flier = At(height, 20, vx: 40);
            for (int i = 0; i < 5; i++) mover.Step(ref flier, 0.1);
            Assert.True(flier.Feet.X < 10, "from " + height);
        }
    }

    [Test]
    public static void BadNumbersDoNoHarm()
    {
        var mover = new BodyMover(Mob, new BoxSource(Floor));
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300 })
        {
            BodyState body = At(0, 50);
            body.Velocity = new Double3(bad, bad, bad);
            mover.Step(ref body, 0.05);
            Assert.True(body.Feet.IsFinite && body.Velocity.IsFinite);
            Assert.True(Math.Abs(body.Feet.X) <= BodyMover.TopSpeed * 0.05 + 1e-9);

            BodyState lost = At(bad, 0, vx: 1);
            mover.Step(ref lost, 0.05);
            Assert.Equal(1.0, lost.Velocity.X);
        }

        foreach (double dt in new[] { double.NaN, -0.1, 1.5 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                BodyState body = At(0, 0);
                mover.Step(ref body, dt);
            });
        }

        foreach (BodySettings wrong in new[]
        {
            Mob with { HalfWidth = 0 }, Mob with { Height = double.NaN }, Mob with { Gravity = -1 }, Mob with { MaxFallSpeed = 0 },
            Mob with { MaxFallSpeed = 1e9 }, Mob with { StepHeight = -1 }, Mob with { GroundFriction = double.PositiveInfinity },
            Mob with { FluidDrag = -1 }, Mob with { FloatSpeed = double.NaN },
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new BodyMover(wrong, new BoxSource()));
        }
    }
}
