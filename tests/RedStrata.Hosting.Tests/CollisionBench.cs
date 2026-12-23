using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Bodies;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Cost of solid objects and of world edits for a game that has none.</summary>
public static class CollisionBench
{
    private sealed class Ground(MaterialId rock) : IBaseField
    {
        public GeneratorKey Key => new("test:ground", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            sample.Surface = Fixed.FromCells(10 + ((x ^ z) & 1));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < sample.Surface.CeilCell ? rock : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }

    [Test(Category = "slow")]
    public static void SolidsAndEditTimings()
    {
        var materials = new MaterialRegistry();
        MaterialId rock = materials.RegisterMaterial("test:rock", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        materials.Freeze();
        var world = new VoxelWorld(WorldLayout.Standard, materials, new Ground(rock));
        var town = new SolidSet();
        for (int i = 0; i < 10_000; i++)
        {
            var at = new Double3(1000 + (i % 100 * 12), 10, i / 100 * 12);
            town.Add([new Aabb(at, at + new Double3(8, 4, 8))], i);
        }

        VoxelCollisionSource[] sources = [new(world), new(world, new SolidSet()), new(world, town)];
        var times = new List<double>[] { [], [], [] };
        var boxes = new List<Aabb>(64);
        const int n = 10_000;
        for (int round = 0; round < 601; round++)
        {
            for (int s = 0; s < 3; s++)
            {
                int which = (s + round) % 3;
                VoxelCollisionSource source = sources[which];
                var clock = Stopwatch.StartNew();
                for (int i = 0; i < n; i++)
                {
                    boxes.Clear();
                    var at = new Double3(i * 0.37 % 30, 9.5, i * 0.73 % 30);
                    source.CollectBoxes(new Aabb(at, at + new Double3(0.6, 1.8, 0.6)), boxes);
                }

                if (round > 0) times[which].Add(clock.Elapsed.TotalNanoseconds / n);
            }
        }

        foreach (List<double> list in times) list.Sort();
        Console.WriteLine($"  collision, median: land {times[0][300]:0.0} ns, with an empty set {times[1][300]:0.0} ns, with 10,000 objects {times[2][300]:0.0} ns; "
            + $"fastest {times[0][0]:0.0} / {times[1][0]:0.0} / {times[2][0]:0.0} ns");

        var physics = new PhysicsWorld(sources[0]);
        for (int i = 0; i < 500; i++)
        {
            physics.CreateBody(new BodyDesc { Shape = BodyShape.Box, HalfExtents = new Double3(0.3, 0.3, 0.3), Mass = 1, Position = new Double3(i % 25, 11.3, i / 25) });
        }

        double quiet = Step(physics, 200);
        double idle = Step(physics, 200);
        var edits = Stopwatch.StartNew();
        for (int i = 0; i < 100_000; i++) physics.NotifyChanged(Aabb.Cell(new Int3(200 + (i % 100), i / 10_000, i / 100 % 100)));
        double told = edits.Elapsed.TotalNanoseconds / 100_000;
        double after = Step(physics, 1);
        Console.WriteLine($"  500 bodies: step while they settle {quiet:0} us, asleep {idle:0} us, after 100,000 edits elsewhere {after:0} us; {told:0} ns per edit");
    }

    private static double Step(PhysicsWorld physics, int steps)
    {
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < steps; i++) physics.Step(1.0 / 60);
        return clock.Elapsed.TotalMicroseconds / steps;
    }
}
