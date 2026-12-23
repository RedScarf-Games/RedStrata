using System;
using System.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;
using RedStrata.Testing;

namespace RedStrata.Gameplay.Tests;

/// <summary><see cref="GameWorld.CreateMover"/> in a world of blocks.</summary>
public static class BodyTests
{
    private const double Dt = 1.0 / 60;
    private static readonly BodySettings Mob = new(0.4, 1.6);

    [Test]
    public static void UnloadedColumnsAreWalls()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files };
        using (GameWorld world = test.Open())
        {
            world.LoadArea(new Double3(200, Flat.Top, 20)); // region (1, 0) starts at x = 128
            world.Voxels.Excavate(new Int3(200, Flat.Top - 1, 20));
            Assert.True(world.Save().Ok);
        }

        files.UnreadablePart = "r.1.0.";
        using GameWorld again = test.Open();
        again.LoadArea(new Double3(120, Flat.Top, 20));
        Assert.False(again.IsColumnLoaded(8, 1));
        BodyMover mover = again.CreateMover(Mob);
        var body = new BodyState { Feet = new Double3(126, Flat.Top, 20.5) };
        for (int i = 0; i < 90; i++)
        {
            body.Velocity = new Double3(4, body.Velocity.Y, 2);
            mover.Step(ref body, Dt);
        }

        Assert.Near(128 - 0.4, body.Feet.X, 1e-3);
        Assert.Near(23.5, body.Feet.Z, 1e-3, "slides along the border");
        Assert.True(body.HitWall && body.Grounded);

        var inside = new BodyState { Feet = new Double3(150, Flat.Top + 5, 20.5), Velocity = new Double3(1, 0, 0) };
        for (int i = 0; i < 10; i++) mover.Step(ref inside, Dt);
        Assert.Equal(new Double3(150, Flat.Top + 5, 20.5), inside.Feet);
        Assert.Throws<ArgumentOutOfRangeException>(() => again.CreateMover(Mob with { HalfWidth = 0 }));
    }

    [Test]
    public static void FiveHundredBodiesDoNotAllocate()
    {
        using var test = new TestWorld { Height = (x, z) => Flat.Top + ((x + z) % 7 == 0 ? 1 : 0) };
        using GameWorld world = test.Open();
        world.LoadArea(new Double3(0.5, Flat.Top, 0.5));
        BodyMover mover = world.CreateMover(Mob with { StepHeight = 1 });
        var bodies = new BodyState[500];
        for (int i = 0; i < bodies.Length; i++) bodies[i].Feet = new Double3(i % 25 - 12 + 0.5, Flat.Top + 3, i / 25 - 10 + 0.5);

        long allocated;
        var watch = new Stopwatch();
        int climbed = 0;
        using (NoGcScope.Enter())
        {
            Run(100);
            watch.Start();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Run(1000);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            watch.Stop();
        }

        Assert.Equal(0L, allocated);
        Assert.True(climbed > 1000, "the bodies must walk over ledges, climbed " + climbed);
        Console.WriteLine($"    500 bodies, 1000 steps: {watch.Elapsed.TotalMilliseconds:F0} ms, {watch.Elapsed.TotalMilliseconds * 0.002:F2} us per body and step");

        void Run(int steps)
        {
            for (int s = 0; s < steps; s++)
            {
                for (int i = 0; i < bodies.Length; i++)
                {
                    ref BodyState body = ref bodies[i];
                    int side = (s / 120 + i) % 4; // walk in a square
                    body.Velocity = new Double3(side == 0 ? 3 : side == 2 ? -3 : 0, body.Velocity.Y, side == 1 ? 3 : side == 3 ? -3 : 0);
                    double y = body.Feet.Y;
                    mover.Step(ref body, Dt);
                    if (body.Feet.Y > y + 0.5) climbed++;
                }
            }
        }
    }
}
