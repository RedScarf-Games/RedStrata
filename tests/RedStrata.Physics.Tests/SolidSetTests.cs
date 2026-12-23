using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Bodies;
using RedStrata.Physics.Character;
using RedStrata.Testing;

namespace RedStrata.Physics.Tests;

public sealed class SolidSetTests
{
    private static Aabb Box(double x, double y, double z, double sx, double sy, double sz) =>
        new(new Double3(x, y, z), new Double3(x + sx, y + sy, z + sz));

    /// <summary>The same set as a list that is searched from end to end.</summary>
    private sealed class Model
    {
        public readonly SortedDictionary<int, (long Tag, Aabb[] Boxes)> Objects = new();

        public List<int> Overlap(Aabb box) =>
            Objects.Where(o => o.Value.Boxes.Any(b => b.Intersects(box))).Select(o => o.Key).ToList();

        public SolidHit Raycast(Double3 origin, Double3 direction, double max)
        {
            Double3 d = direction / direction.Length;
            SolidHit best = default;
            foreach ((int id, (long tag, Aabb[] boxes)) in Objects)
            {
                foreach (Aabb box in boxes)
                {
                    double enter = double.NegativeInfinity;
                    double leave = double.PositiveInfinity;
                    Int3 normal = default;
                    for (int axis = 0; axis < 3; axis++)
                    {
                        if (d[axis] == 0)
                        {
                            if (origin[axis] < box.Min[axis] || origin[axis] > box.Max[axis]) leave = double.NegativeInfinity;
                            continue;
                        }

                        bool forward = d[axis] > 0;
                        double near = ((forward ? box.Min : box.Max)[axis] - origin[axis]) / d[axis];
                        double far = ((forward ? box.Max : box.Min)[axis] - origin[axis]) / d[axis];
                        if (near > enter)
                        {
                            enter = near;
                            int side = forward ? -1 : 1;
                            normal = axis == 0 ? new Int3(side, 0, 0) : axis == 1 ? new Int3(0, side, 0) : new Int3(0, 0, side);
                        }

                        leave = Math.Min(leave, far);
                    }

                    if (enter < 0 || enter > leave || enter > max || (best.Id != 0 && enter >= best.Distance)) continue;
                    best = new SolidHit(id, tag, origin + d * enter, normal, enter);
                }
            }

            return best;
        }
    }

    [Test]
    public void RandomOperationsMatchAPlainList()
    {
        for (int seed = 1; seed <= 4; seed++) PlayRandomly(seed, spread: seed % 2 == 0 ? 60 : 400);
    }

    private static void PlayRandomly(int seed, int spread)
    {
        var random = new Random(seed);
        var set = new SolidSet();
        var model = new Model();
        var removed = new List<int>();
        var changes = new List<Aabb>();
        set.Changed += changes.Add;
        var ids = new int[2000];
        var boxes = new List<Aabb>();

        // Whole metres often, so that boxes end exactly at buckets and touch each other.
        double At(double range)
        {
            double value = (random.NextDouble() * 2 - 1) * range;
            return random.Next(2) == 0 ? Math.Round(value / 8) * 8 : value;
        }

        double Size(double most) => random.Next(2) == 0 ? random.Next(1, (int)most + 1) : 0.1 + (random.NextDouble() * (most - 0.1));

        for (int step = 0; step < 6000; step++)
        {
            string where = "seed " + seed + " step " + step;
            int kind = random.Next(10);
            changes.Clear();
            if (kind < (model.Objects.Count < 300 ? 4 : 2))
            {
                var parts = new Aabb[random.Next(3) == 0 ? random.Next(2, 6) : 1];
                double most = random.Next(12) == 0 ? 90 : 12;
                var corner = new Double3(At(spread), At(20), At(spread));
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = Box(corner.X + (i * random.Next(0, 10)), corner.Y, corner.Z - (i * random.Next(0, 10)), Size(most), Size(12), Size(most));
                }

                long tag = random.NextInt64();
                int id = set.Add(parts, tag);
                Assert.False(model.Objects.ContainsKey(id) || removed.Contains(id), where + ": id " + id + " came twice");
                model.Objects.Add(id, (tag, parts));
                Assert.Equal(1, changes.Count);
            }
            else if (kind < 5 && model.Objects.Count > 0)
            {
                int id = model.Objects.Keys.ElementAt(random.Next(model.Objects.Count));
                Assert.True(set.TryGet(id, out long tag, out Aabb bounds) && tag == model.Objects[id].Tag, where);
                Assert.True(set.Remove(id), where);
                model.Objects.Remove(id);
                removed.Add(id);
                Assert.Equal(1, changes.Count);
                Assert.Equal(bounds, changes[0]);
            }
            else if (kind == 5 && removed.Count > 0)
            {
                int id = removed[random.Next(removed.Count)];
                Assert.False(set.Remove(id) || set.TryGet(id, out _, out _), where + ": an old id works");
                Assert.Equal(0, changes.Count);
            }
            else if (kind < 8)
            {
                double most = random.Next(10) == 0 ? spread * 2 : 20;
                Aabb box = Box(At(spread), At(20), At(spread), Size(most), Size(20), Size(most));
                List<int> expected = model.Overlap(box);
                int count = set.Overlap(in box, ids);
                Assert.Equal(expected.Count, count, where);
                Assert.SequenceEqual(expected.ToArray(), ids.Take(count).Order().ToArray());
                Assert.Equal(count, set.Overlap(in box, default), where);
                boxes.Clear();
                set.CollectBoxes(in box, boxes);
                Assert.SequenceEqual(
                    Sorted(model.Objects.Values.SelectMany(o => o.Boxes).Where(b => b.Intersects(box))), Sorted(boxes));
            }
            else
            {
                var origin = new Double3(At(spread), At(20), At(spread));
                Double3 direction = random.Next(3) switch
                {
                    0 => new Double3(random.Next(-1, 2), random.Next(-1, 2), random.Next(-1, 2)),
                    1 => new Double3(random.NextDouble() - 0.5, (random.NextDouble() - 0.5) * 0.1, random.NextDouble() - 0.5),
                    _ => new Double3(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5),
                };
                if (direction == default) continue;
                double max = random.Next(4) == 0 ? 3000 : random.NextDouble() * spread;
                SolidHit expected = model.Raycast(origin, direction, max);
                Assert.Equal(expected.Id != 0, set.TryRaycast(origin, direction, max, out SolidHit hit), where);
                Assert.Equal(expected, hit, where);
            }

            Assert.Equal(model.Objects.Count, set.Count, where);
        }

        foreach (int id in model.Objects.Keys.ToArray()) Assert.True(set.Remove(id));
        Assert.Equal(0, set.Overlap(Box(-1000, -1000, -1000, 2000, 2000, 2000), ids));
        Assert.False(set.TryRaycast(new Double3(-1000, 0, 0), Double3.UnitX, 5000, out _));
    }

    private static Aabb[] Sorted(IEnumerable<Aabb> boxes) =>
        boxes.OrderBy(b => b.Min.X).ThenBy(b => b.Min.Y).ThenBy(b => b.Min.Z).ThenBy(b => b.Max.X).ThenBy(b => b.Max.Y).ThenBy(b => b.Max.Z).ToArray();

    [Test]
    public void WrongObjectsAreRefusedAndChangeNothing()
    {
        var set = new SolidSet();
        set.Changed += _ => Assert.Fail("changed");
        Aabb good = Box(0, 0, 0, 1, 1, 1);
        Aabb[][] wrong =
        [
            [],
            Enumerable.Repeat(good, SolidSet.MaxBoxes + 1).ToArray(),
            [good, Box(0, 0, 0, 1, 0, 1)],
            [Box(0, 0, 0, -1, 1, 1)],
            [Box(double.NaN, 0, 0, 1, 1, 1)],
            [Box(0, 0, 0, double.PositiveInfinity, 1, 1)],
            [Box(1e9, 0, 0, 1, 1, 1)],
            [good, Box(SolidSet.MaxLength, 0, 0, 1, 1, 1)],
        ];
        for (int i = 0; i < wrong.Length; i++)
        {
            Aabb[] boxes = wrong[i];
            Assert.Throws<ArgumentException>(() => set.Add(boxes, 0), "case " + i);
        }

        Assert.Equal(0, set.Count);
        Assert.False(set.Remove(0) || set.Remove(-1) || set.Remove(1));
        Assert.False(set.TryRaycast(default, default, 10, out _));
        Assert.False(set.TryRaycast(new Double3(double.NaN, 0, 0), Double3.UnitX, 10, out _));
    }

    [Test]
    public void ATurnMatchesTheYawOfMeshes()
    {
        Aabb[] model = [Box(-1, 0, 2, 3, 1, 5), Box(0.25, -1, -4, 1, 2, 0.5)];
        var place = new Double3(100, 7, -50);
        var turned = new Aabb[2];
        for (int turns = -5; turns <= 6; turns++)
        {
            SolidSet.Turn(model, turns, place, turned);
            double yaw = turns * Math.PI / 2;
            for (int i = 0; i < 2; i++)
            {
                Double3 a = Turned(model[i].Min, yaw) + place;
                Double3 b = Turned(model[i].Max, yaw) + place;
                Assert.Near(0, (Double3.Min(a, b) - turned[i].Min).Length, 1e-9);
                Assert.Near(0, (Double3.Max(a, b) - turned[i].Max).Length, 1e-9);
            }
        }

        SolidSet.Turn(model, 4, default, turned);
        Assert.SequenceEqual(model, turned);

        // +Z goes to +X with one turn.
        static Double3 Turned(Double3 p, double yaw) =>
            new((p.X * Math.Cos(yaw)) + (p.Z * Math.Sin(yaw)), p.Y, (p.Z * Math.Cos(yaw)) - (p.X * Math.Sin(yaw)));
    }

    /// <summary>What the documentation says about a body that stands where an object is added.</summary>
    [Test]
    public void ABodyInsideANewObject()
    {
        var set = new SolidSet();
        int floor = set.Add([Box(-50, -1, -50, 100, 1, 100)], 0);
        Assert.Equal(1, floor);

        // A low object lifts a mover on its top, a high one holds it still until it goes away.
        var mover = new BodyMover(new BodySettings(0.3, 1.8), set);
        var body = new BodyState { Feet = new Double3(0, 0, 0) };
        int low = set.Add([Box(-2, 0, -2, 4, 3, 4)], 0);
        mover.Step(ref body, 0.02);
        Assert.Near(3, body.Feet.Y, 0.01);
        set.Remove(low);
        body = new BodyState { Feet = new Double3(0, 0, 0) };
        int high = set.Add([Box(-2, 0, -2, 4, 20, 4)], 0);
        body.Velocity = new Double3(3, 0, 0);
        mover.Step(ref body, 0.02);
        Assert.Equal(new Double3(0, 0, 0), body.Feet);

        // A character walks out and cannot come in again.
        Aabb person = Aabb.FromFeet(new Double3(0, 0, 0), 0.6, 1.8);
        var scratch = new List<Aabb>();
        Double3 moved = Collision.VoxelSweep.Move(person, new Double3(4, 0, 0), set, scratch).Moved;
        Assert.Near(4, moved.X, 1e-6);
        Assert.Near(-1.7, Collision.VoxelSweep.Move(person.Offset(moved), new Double3(-4, 0, 0), set, scratch).Moved.X, 1e-6);

        // A rigid body leaves on the nearest side: this one to +X, the one deep inside down into the ground.
        var world = new PhysicsWorld(set);
        set.Changed += box => world.NotifyChanged(in box);
        BodyHandle edge = world.CreateBody(Crate(2.1));
        BodyHandle deep = world.CreateBody(Crate(1));
        for (int i = 0; i < 120; i++) world.Step(1.0 / 60);
        Assert.Near(2.4, world.GetPosition(edge).X, 0.05);
        Assert.Near(0.4, world.GetPosition(edge).Y, 0.05);
        Assert.True(world.GetPosition(deep).Y < 0 && world.IsSleeping(deep));

        // It comes up again when the object goes.
        Assert.True(set.Remove(high));
        for (int i = 0; i < 120; i++) world.Step(1.0 / 60);
        Assert.Near(0.4, world.GetPosition(deep).Y, 0.05);

        static BodyDesc Crate(double x) => new()
        {
            Shape = BodyShape.Box, HalfExtents = new Double3(0.4, 0.4, 0.4), Mass = 1, Position = new Double3(x, 0.4, 0),
        };
    }

    [Test]
    public void QueriesDoNotAllocate()
    {
        SolidSet set = Town(1000, out double side);
        var ids = new int[64];
        var boxes = new List<Aabb>(256);
        double sum = Query(set, side, ids, boxes, 100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        sum += Query(set, side, ids, boxes, 2000);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(sum > 0);
    }

    private static double Query(SolidSet set, double side, int[] ids, List<Aabb> boxes, int count)
    {
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            var at = new Double3(i * 7.31 % side, 1, i * 13.7 % side);
            var box = new Aabb(at, at + new Double3(6, 4, 8));
            sum += set.Overlap(in box, ids);
            boxes.Clear();
            set.CollectBoxes(in box, boxes);
            sum += boxes.Count;
            if (set.TryRaycast(at + new Double3(0, 30, 0), new Double3(1, -0.4, 0.7), 200, out SolidHit hit)) sum += hit.Distance;
        }

        return sum;
    }

    /// <summary>Houses of three boxes on a grid of 12 m.</summary>
    private static SolidSet Town(int count, out double side)
    {
        var set = new SolidSet();
        int row = (int)Math.Ceiling(Math.Sqrt(count));
        side = row * 12.0;
        for (int i = 0; i < count; i++)
        {
            double x = i % row * 12.0;
            double z = i / row * 12.0;
            set.Add([Box(x, 0, z, 8, 3, 6), Box(x + 1, 3, z + 1, 6, 2, 4), Box(x + 8, 0, z + 1, 2, 2, 2)], i);
        }

        return set;
    }

    [Test(Category = "slow")]
    public void Timings()
    {
        SolidSet set = Town(10_000, out double side);
        var ids = new int[64];
        var boxes = new List<Aabb>(256);
        Query(set, side, ids, boxes, 200_000);
        double overlap = double.MaxValue, collect = double.MaxValue, ray = double.MaxValue, free = double.MaxValue, change = double.MaxValue;
        const int n = 100_000;
        double sum = 0;
        for (int round = 0; round < 7; round++)
        {
            overlap = Math.Min(overlap, Time(at => sum += set.Overlap(new Aabb(at, at + new Double3(6, 4, 8)), ids)));
            free = Math.Min(free, Time(at => sum += set.Overlap(new Aabb(at, at + new Double3(60, 4, 60)), default)));
            collect = Math.Min(collect, Time(at =>
            {
                boxes.Clear();
                set.CollectBoxes(new Aabb(at, at + new Double3(0.6, 1.8, 0.6)), boxes);
            }));
            ray = Math.Min(ray, Time(at => sum += set.TryRaycast(at + new Double3(0, 30, 0), new Double3(1, -0.4, 0.7), 200, out SolidHit hit) ? hit.Distance : 0));
            change = Math.Min(change, Time(at => set.Remove(set.Add([new Aabb(at, at + new Double3(8, 4, 8))], 0))));
        }

        Console.WriteLine($"  10,000 objects: overlap of a house {overlap:0} ns, of 60 x 60 m {free:0} ns, boxes at a person {collect:0} ns, "
            + $"ray {ray:0} ns, add and remove {change:0} ns ({sum:0})");
        Assert.True(overlap < 5000 && collect < 5000, "slower than 5 microseconds");

        double Time(Action<Double3> query)
        {
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < n; i++) query(new Double3(i * 7.31 % side, 1, i * 13.7 % side));
            return clock.Elapsed.TotalNanoseconds / n;
        }
    }
}
