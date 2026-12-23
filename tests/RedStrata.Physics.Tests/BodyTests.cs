using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Bodies;
using RedStrata.Testing;

namespace RedStrata.Physics.Tests;

public sealed class BodyTests
{
    private const double Dt = 1.0 / 120.0;

    /// <summary>A 40 x 40 floor of solid unit cells at y = 0 (top surface at y = 1). Bodies are placed around x = z = 20.</summary>
    private static GridCollisionSource MakeGround()
    {
        var grid = new GridCollisionSource(40, 40, 40);
        for (int x = 0; x < 40; x++)
        {
            for (int z = 0; z < 40; z++) grid.SetSolid(x, 0, z);
        }
        return grid;
    }

    private static BodyDesc Box(Double3 position, double mass = 1.0) => new BodyDesc
    {
        Shape = BodyShape.Box,
        HalfExtents = new Double3(0.5, 0.5, 0.5),
        Mass = mass,
        Position = position,
    };

    [Test]
    public void FallingBoxRestsOnVoxelGroundAtCorrectHeight()
    {
        var world = new PhysicsWorld(MakeGround());
        BodyHandle box = world.CreateBody(Box(new Double3(20, 5, 20)));

        for (int i = 0; i < 600; i++) world.Step(Dt);

        // Ground top is y = 1, so a 1 m cube rests with its centre at y = 1.5.
        Assert.Near(1.5, world.GetPosition(box).Y, 0.05, "box must rest on the voxel floor");
    }

    [Test]
    public void AStackFallsWhenTheGroundUnderItIsTakenAway()
    {
        GridCollisionSource ground = MakeGround();
        ground.SetSolid(20, 3, 20);
        ground.SetSolid(30, 3, 30);
        var world = new PhysicsWorld(ground);
        // The highest one first, so the wake has to go against the order of the bodies.
        var stack = new BodyHandle[5];
        for (int i = 4; i >= 0; i--) stack[i] = world.CreateBody(Box(new Double3(20.5, 4.5 + i, 20.5)));
        BodyHandle other = world.CreateBody(Box(new Double3(30.5, 4.5, 30.5)));
        for (int i = 0; i < 600; i++) world.Step(Dt);
        foreach (BodyHandle body in stack) Assert.True(world.IsSleeping(body), "precondition: the stack sleeps");

        ground.SetSolid(20, 3, 20, false);
        world.Step(Dt);
        Assert.True(world.IsSleeping(stack[0]), "nobody told it");
        world.NotifyChanged(Aabb.Cell(new Int3(20, 3, 20)));
        world.Step(Dt);
        foreach (BodyHandle body in stack) Assert.False(world.IsSleeping(body));
        Assert.True(world.IsSleeping(other));
        for (int i = 0; i < 600; i++) world.Step(Dt);
        for (int i = 0; i < 5; i++) Assert.Near(1.5 + i, world.GetPosition(stack[i]).Y, 0.1);
        foreach (BodyHandle body in stack) Assert.True(world.IsSleeping(body), "it sleeps again");
    }

    [Test]
    public void ManyChangesReachEverySleeperAndNoMoreThanNeeded()
    {
        GridCollisionSource ground = MakeGround();
        var world = new PhysicsWorld(ground);
        var bodies = new BodyHandle[40 * 40 / 16];
        for (int i = 0; i < bodies.Length; i++) bodies[i] = world.CreateBody(Box(new Double3(2 + (i % 10 * 4), 1.5, 2 + (i / 10 * 4))));
        for (int i = 0; i < 200; i++) world.Step(Dt);

        // Sixty single cells far from each other, more than the world keeps apart.
        for (int i = 0; i < 60; i++) world.NotifyChanged(Aabb.Cell(new Int3(1 + (i % 10 * 4), 0, 1 + (i / 10 * 4))));
        world.Step(Dt);
        for (int i = 0; i < 60; i++) Assert.False(world.IsSleeping(bodies[i]), "body " + i);
        Assert.True(world.IsSleeping(bodies[99]));

        // A large edit cell by cell is one box: the bodies beside it sleep on.
        for (int i = 0; i < 200; i++) world.Step(Dt);
        for (int x = 0; x < 16; x++)
        {
            for (int y = 0; y < 16; y++)
            {
                for (int z = 0; z < 16; z++) world.NotifyChanged(Aabb.Cell(new Int3(x, y, z)));
            }
        }

        world.Step(Dt);
        for (int i = 0; i < bodies.Length; i++) Assert.Equal(i % 10 >= 4 || i / 10 >= 4, world.IsSleeping(bodies[i]), "body " + i);
    }

    [Test]
    public void RestitutionBounceHeightRatioMatchesCoefficient()
    {
        var world = new PhysicsWorld(MakeGround());
        var desc = Box(new Double3(20, 4, 20)) with { Restitution = 0.5 };
        BodyHandle box = world.CreateBody(desc);

        // Fall until the first impact, then track the apex of the first bounce.
        double dropped = 0;
        double startY = world.GetPosition(box).Y;
        for (int i = 0; i < 2000; i++)
        {
            world.Step(Dt);
            if (world.GetVelocity(box).Y > 0) break;
        }
        // Impact velocity is the velocity before the bounce; the rest centre is 1.5.
        dropped = startY - 1.5;

        double peak = world.GetPosition(box).Y;
        for (int i = 0; i < 2000 && world.GetVelocity(box).Y > 0; i++)
        {
            world.Step(Dt);
            peak = Math.Max(peak, world.GetPosition(box).Y);
        }

        // Apex height after bounce = e^2 * drop height. e = 0.5 gives 0.25.
        double ratio = (peak - 1.5) / dropped;
        Assert.Near(0.25, ratio, 0.05, "bounce apex must scale with restitution squared");
    }

    [Test]
    public void FrictionStopsSlidingBox()
    {
        var world = new PhysicsWorld(MakeGround());
        var desc = Box(new Double3(20, 1.5, 20)) with { Friction = 0.5, Velocity = new Double3(3, 0, 0) };
        BodyHandle box = world.CreateBody(desc);

        for (int i = 0; i < 240; i++) world.Step(Dt);

        Double3 v = world.GetVelocity(box);
        Assert.Near(0.0, v.X, 0.05, "Coulomb friction must stop the slide");
        // Stopping distance is v^2 / (2 mu g), roughly 0.92 m.
        double moved = world.GetPosition(box).X - 20;
        Assert.True(moved > 0.7 && moved < 1.2, "slide distance must match friction deceleration");
    }

    [Test]
    public void AwakeBodiesAreTheMovingOnes()
    {
        var world = new PhysicsWorld(MakeGround());
        BodyHandle resting = world.CreateBody(Box(new Double3(20, 1.6, 20)));
        BodyHandle gone = world.CreateBody(Box(new Double3(25, 1.6, 20)));
        world.CreateBody(new BodyDesc { Motion = BodyMotion.Static, Position = new Double3(30, 1.5, 20) });
        for (int i = 0; i < 1800; i++) world.Step(Dt);
        BodyHandle falling = world.CreateBody(Box(new Double3(10, 30, 20)));
        world.DestroyBody(gone);

        var awake = new List<BodyHandle>();
        Assert.Equal(1, world.CopyAwakeBodies(awake));
        Assert.Equal(falling, awake[0]);
        world.ApplyImpulse(resting, new Double3(0, 1, 0));
        Assert.Equal(2, world.CopyAwakeBodies(awake));
        Assert.Equal(3, awake.Count, "appends");
    }

    [Test]
    public void ThreeBoxStackSettlesAndSleeps()
    {
        var world = new PhysicsWorld(MakeGround());
        BodyHandle a = world.CreateBody(Box(new Double3(20, 1.6, 20)));
        BodyHandle b = world.CreateBody(Box(new Double3(20, 2.7, 20)));
        BodyHandle c = world.CreateBody(Box(new Double3(20, 3.8, 20)));

        for (int i = 0; i < 1800; i++) world.Step(Dt);

        Assert.Near(1.5, world.GetPosition(a).Y, 0.05, "bottom box height");
        Assert.Near(2.5, world.GetPosition(b).Y, 0.05, "middle box height");
        Assert.Near(3.5, world.GetPosition(c).Y, 0.05, "top box height");
        Assert.True(world.IsSleeping(a), "bottom box must sleep");
        Assert.True(world.IsSleeping(b), "middle box must sleep");
        Assert.True(world.IsSleeping(c), "top box must sleep");
    }


    [Test]
    public void SphereRestsOnStaticBoxWithoutPenetration()
    {
        var world = new PhysicsWorld();
        world.CreateBody(new BodyDesc
        {
            Shape = BodyShape.Box,
            HalfExtents = new Double3(1, 1, 1),
            Motion = BodyMotion.Static,
            Position = new Double3(0, 0, 0),
        });
        BodyHandle ball = world.CreateBody(new BodyDesc
        {
            Shape = BodyShape.Sphere,
            Radius = 0.5,
            Position = new Double3(0, 3, 0),
        });

        double minY = double.MaxValue;
        for (int i = 0; i < 1200; i++)
        {
            world.Step(Dt);
            minY = Math.Min(minY, world.GetPosition(ball).Y);
        }

        // Static box top is y = 1, so the sphere centre rests at y = 1.5.
        Assert.Near(1.5, world.GetPosition(ball).Y, 0.05, "sphere must rest on the box top");
        Assert.True(minY > 1.45, "sphere must never sink into the box");
    }

    [Test]
    public void OverlappingSpheresSeparate()
    {
        var world = new PhysicsWorld { Gravity = Double3.Zero };
        var sphere = new BodyDesc { Shape = BodyShape.Sphere, Radius = 0.5, Restitution = 0.0 };
        BodyHandle a = world.CreateBody(sphere with { Position = new Double3(0, 5, 0), Velocity = new Double3(1, 0, 0) });
        BodyHandle b = world.CreateBody(sphere with { Position = new Double3(0.5, 5, 0), Velocity = new Double3(-1, 0, 0) });

        for (int i = 0; i < 240; i++) world.Step(Dt);

        double distance = (world.GetPosition(a) - world.GetPosition(b)).Length;
        Assert.True(distance >= 0.98, "spheres must be pushed apart to at least their combined radius");
    }

    [Test]
    public void TriggerReportsEnterAndExit()
    {
        var world = new PhysicsWorld { Gravity = new Double3(0, -9.81, 0) };
        BodyHandle trigger = world.CreateBody(new BodyDesc
        {
            Shape = BodyShape.Box,
            HalfExtents = new Double3(1, 1, 1),
            Motion = BodyMotion.Static,
            IsTrigger = true,
            Position = new Double3(0, 0, 0),
        });
        BodyHandle ball = world.CreateBody(new BodyDesc
        {
            Shape = BodyShape.Sphere,
            Radius = 0.25,
            Position = new Double3(0, 4, 0),
        });

        var events = new List<TriggerEvent>();
        var seen = new List<TriggerEvent>();
        for (int i = 0; i < 1200; i++)
        {
            world.Step(Dt);
            events.Clear();
            world.DrainTriggerEvents(events);
            seen.AddRange(events);
        }

        Assert.True(seen.Count >= 2, "trigger must report enter and exit");
        Assert.True(seen[0].Entered, "first event must be an enter");
        Assert.True(seen[0].Trigger == trigger && seen[0].Other == ball, "enter event must name the trigger and the body");
        Assert.False(seen[seen.Count - 1].Entered, "last event must be an exit");
        Assert.True(world.GetPosition(ball).Y < -3, "trigger must not block the body");
    }

    [Test]
    public void BuoyantBoxFloatsAtEquilibriumDepth()
    {
        // Water surface at y = 0. Box is 1 m^3 with density 1000 and mass 500, so equilibrium is half submerged,
        // which puts its centre at the surface.
        var fluid = new BoxFluidSource(new Aabb(new Double3(10, -10, 10), new Double3(30, 0, 30)), 1000);
        var world = new PhysicsWorld(null, fluid);
        BodyHandle box = world.CreateBody(Box(new Double3(20, 2, 20), mass: 500));

        for (int i = 0; i < 2400; i++) world.Step(Dt);

        Assert.Near(0.0, world.GetPosition(box).Y, 0.05, "box must float with its centre at the surface");
    }

    [Test]
    public void RaycastReturnsNearestBody()
    {
        var world = new PhysicsWorld { Gravity = Double3.Zero };
        BodyHandle far = world.CreateBody(Box(new Double3(10, 0, 0)));
        BodyHandle near = world.CreateBody(Box(new Double3(5, 0, 0)));

        bool hit = world.RaycastBodies(Double3.Zero, new Double3(1, 0, 0), 100, uint.MaxValue, out BodyHit result);

        Assert.True(hit, "ray must hit a body");
        Assert.True(result.Body == near, "nearest body must be returned");
        Assert.Near(4.5, result.Distance, 0.01, "distance must be to the near face");
        Assert.True(result.Body != far, "far body must not be returned");
    }

    [Test]
    public void IdenticalRunsAreBitwiseDeterministic()
    {
        double[] first = RunDeterminismScene();
        double[] second = RunDeterminismScene();

        Assert.Equal(first.Length, second.Length, "sample count must match");
        for (int i = 0; i < first.Length; i++)
        {
            Assert.Equal(BitConverter.DoubleToInt64Bits(first[i]), BitConverter.DoubleToInt64Bits(second[i]),
                "run results must be bitwise identical");
        }
    }

    private static double[] RunDeterminismScene()
    {
        var world = new PhysicsWorld(MakeGround());
        var handles = new BodyHandle[4];
        handles[0] = world.CreateBody(Box(new Double3(20, 6, 20)));
        handles[1] = world.CreateBody(Box(new Double3(20.3, 9, 20)) with { Velocity = new Double3(0, -1, 0) });
        handles[2] = world.CreateBody(new BodyDesc { Shape = BodyShape.Sphere, Radius = 0.4, Restitution = 0.6, Position = new Double3(21, 7, 20) });
        handles[3] = world.CreateBody(Box(new Double3(19, 4, 21)) with { Restitution = 0.3, Friction = 0.2 });

        var result = new double[5000 / 50 * 12];
        int k = 0;
        for (int i = 0; i < 5000; i++)
        {
            world.Step(Dt);
            if (i % 50 != 0) continue;
            for (int h = 0; h < handles.Length; h++)
            {
                Double3 p = world.GetPosition(handles[h]);
                Double3 v = world.GetVelocity(handles[h]);
                result[k++] = p.X;
                result[k++] = p.Y;
                result[k++] = p.Z;
            }
        }
        return result;
    }

    /// <summary>Two boxes on a support in the air, asleep. The support goes in some way, and both fall.</summary>
    private static void FallsWhenTheSupportGoes(BodyMotion motion, Action<PhysicsWorld, BodyHandle> go)
    {
        var world = new PhysicsWorld();
        BodyHandle support = world.CreateBody(new BodyDesc { Shape = BodyShape.Box, Motion = motion, HalfExtents = new Double3(1, 0.5, 1), Position = new Double3(0, 10, 0) });
        BodyHandle lower = world.CreateBody(Box(new Double3(0, 11, 0)));
        BodyHandle upper = world.CreateBody(Box(new Double3(0, 12, 0)));
        BodyHandle aside = world.CreateBody(new BodyDesc { Shape = BodyShape.Box, Motion = BodyMotion.Static, HalfExtents = new Double3(1, 0.5, 1), Position = new Double3(6, 10, 0) });
        BodyHandle other = world.CreateBody(Box(new Double3(6, 11, 0)));
        for (int i = 0; i < 300; i++) world.Step(Dt);
        Assert.True(world.IsSleeping(lower) && world.IsSleeping(upper) && world.IsSleeping(other), "the boxes must sleep first");
        double was = world.GetPosition(upper).Y;

        go(world, support);
        for (int i = 0; i < 120; i++) world.Step(Dt);
        Assert.True(world.GetPosition(lower).Y < 8, "lower box at " + world.GetPosition(lower).Y);
        Assert.True(world.GetPosition(upper).Y < was - 2, "upper box at " + world.GetPosition(upper).Y);
        Assert.True(world.IsSleeping(other) && world.IsValid(aside), "a box elsewhere sleeps on");
    }

    [Test]
    public void SleepersFallWhenTheBodyUnderThemIsDestroyed()
    {
        FallsWhenTheSupportGoes(BodyMotion.Static, (world, support) => world.DestroyBody(support));
        FallsWhenTheSupportGoes(BodyMotion.Kinematic, (world, support) => world.DestroyBody(support));
    }

    [Test]
    public void SleepersFallWhenTheBodyUnderThemIsMoved()
    {
        FallsWhenTheSupportGoes(BodyMotion.Static, (world, support) => world.SetPosition(support, new Double3(0, 10, 40)));
    }

    [Test]
    public void SleepersFallWhenThePlatformUnderThemLeaves()
    {
        FallsWhenTheSupportGoes(BodyMotion.Kinematic, (world, support) => world.SetVelocity(support, new Double3(0, 0, 30)));
        FallsWhenTheSupportGoes(BodyMotion.Kinematic, (world, support) => world.SetVelocity(support, new Double3(0, -30, 0)));
    }

    /// <summary>A platform that rises takes the sleeper with it, and one placed into a sleeper pushes it out.</summary>
    [Test]
    public void APlatformThatComesWakesSleepers()
    {
        foreach (bool placed in new[] { false, true })
        {
            var world = new PhysicsWorld();
            BodyHandle platform = world.CreateBody(new BodyDesc { Shape = BodyShape.Box, Motion = BodyMotion.Kinematic, HalfExtents = new Double3(1, 0.5, 1), Position = new Double3(0, 10, 0) });
            BodyHandle box = world.CreateBody(Box(new Double3(0, 11, 0)));
            for (int i = 0; i < 300; i++) world.Step(Dt);
            Assert.True(world.IsSleeping(box));
            if (placed) world.SetPosition(platform, new Double3(0, 10.3, 0));
            else world.SetVelocity(platform, new Double3(0, 1, 0));
            for (int i = 0; i < 60; i++) world.Step(Dt);
            Assert.Near(world.GetPosition(platform).Y + 1, world.GetPosition(box).Y, 0.05);
        }
    }

    /// <summary>Setting the place where a body is already, as a game may do each step, disturbs nobody.</summary>
    [Test]
    public void ABodyThatStaysWakesNobody()
    {
        var world = new PhysicsWorld();
        BodyHandle platform = world.CreateBody(new BodyDesc { Shape = BodyShape.Box, Motion = BodyMotion.Kinematic, HalfExtents = new Double3(1, 0.5, 1), Position = new Double3(0, 10, 0) });
        BodyHandle box = world.CreateBody(Box(new Double3(0, 11, 0)));
        for (int i = 0; i < 300; i++)
        {
            world.SetPosition(platform, new Double3(0, 10, 0));
            world.Step(Dt);
        }

        Assert.True(world.IsSleeping(box));
        BodyHandle zone = world.CreateBody(new BodyDesc { Shape = BodyShape.Box, Motion = BodyMotion.Static, IsTrigger = true, HalfExtents = new Double3(1, 1, 1), Position = new Double3(0, 11, 0) });
        world.SetPosition(zone, new Double3(0, 11.5, 0));
        world.DestroyBody(zone);
        world.Step(Dt);
        Assert.True(world.IsSleeping(box), "a trigger holds nothing");
    }

    [Test]
    public void ASleeperFallsWhenTheBoxUnderItIsPushedOut()
    {
        var world = new PhysicsWorld(MakeGround());
        BodyHandle lower = world.CreateBody(Box(new Double3(20, 1.5, 20)));
        BodyHandle upper = world.CreateBody(Box(new Double3(20, 2.5, 20)));
        BodyHandle passer = world.CreateBody(Box(new Double3(20, 1.5, 30)));
        BodyHandle beside = world.CreateBody(Box(new Double3(20, 1.5, 31.01)));
        for (int i = 0; i < 300; i++) world.Step(Dt);
        Assert.True(world.IsSleeping(lower) && world.IsSleeping(upper) && world.IsSleeping(beside), "the boxes must sleep first");
        world.SetVelocity(lower, new Double3(12, 0, 0));
        world.SetVelocity(passer, new Double3(12, 0, 0));
        world.Step(Dt);
        Assert.True(world.IsSleeping(beside), "only what lies on top of a moving body wakes");
        for (int i = 0; i < 600; i++) world.Step(Dt);
        Assert.Near(1.5, world.GetPosition(upper).Y, 0.05);
        Assert.True(world.IsSleeping(lower) && world.IsSleeping(upper), "they sleep again");
    }

    [Test]
    public void SteadyStateStepAllocatesNothing()
    {
        var world = new PhysicsWorld(MakeGround());
        world.CreateBody(Box(new Double3(20, 1.6, 20)));
        world.CreateBody(Box(new Double3(20, 2.7, 20)));
        world.CreateBody(new BodyDesc { Shape = BodyShape.Sphere, Radius = 0.5, Position = new Double3(22, 5, 20) });
        world.CreateBody(new BodyDesc { Shape = BodyShape.Box, Motion = BodyMotion.Static, HalfExtents = new Double3(1, 1, 1), Position = new Double3(26, 1, 20) });
        world.CreateBody(new BodyDesc { Shape = BodyShape.Box, IsTrigger = true, HalfExtents = new Double3(1, 1, 1), Position = new Double3(22, 1.5, 20) });

        using NoGcScope noGc = NoGcScope.Enter();
        // Warm up so pooled buffers reach their steady sizes.
        for (int i = 0; i < 1000; i++) world.Step(Dt);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) world.Step(Dt);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, after - before, "steady-state Step must not allocate");
    }
}
