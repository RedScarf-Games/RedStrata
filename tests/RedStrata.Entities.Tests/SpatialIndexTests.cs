using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities.Spatial;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests.Spatial;

public sealed class SpatialIndexTests
{
    private struct CountVisitor : ISpatialVisitor
    {
        public int Visited;
        public bool Visit(ulong id, Double3 position)
        {
            Visited++;
            return true;
        }
    }

    private struct StopVisitor : ISpatialVisitor
    {
        public int Visited;
        public bool Visit(ulong id, Double3 position)
        {
            Visited++;
            return false;
        }
    }

    private static Double3 RandomPoint(Random rng, double extent)
    {
        return new Double3(
            (rng.NextDouble() * 2 - 1) * extent,
            (rng.NextDouble() * 2 - 1) * 40,
            (rng.NextDouble() * 2 - 1) * extent);
    }

    private static List<ulong> BruteRadius(Double3[] pts, Double3 c, double r)
    {
        var list = new List<(double d2, ulong id)>();
        for (int i = 0; i < pts.Length; i++)
        {
            double dx = pts[i].X - c.X, dy = pts[i].Y - c.Y, dz = pts[i].Z - c.Z;
            double d2 = dx * dx + dy * dy + dz * dz;
            if (d2 <= r * r)
            {
                list.Add((d2, (ulong)i));
            }
        }

        list.Sort((a, b) => a.d2 != b.d2 ? a.d2.CompareTo(b.d2) : a.id.CompareTo(b.id));
        var ids = new List<ulong>();
        foreach (var t in list)
        {
            ids.Add(t.id);
        }

        return ids;
    }

    private static List<ulong> BruteAabb(Double3[] pts, in Aabb box)
    {
        var ids = new List<ulong>();
        for (int i = 0; i < pts.Length; i++)
        {
            if (box.Contains(pts[i]))
            {
                ids.Add((ulong)i);
            }
        }

        return ids;
    }

    private static void AssertSame(List<ulong> expected, List<ulong> actual, string what)
    {
        Assert.Equal(expected.Count, actual.Count, what + " count");
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i], actual[i], what + " element " + i);
        }
    }

    [Test]
    public void InsertUpdateRemoveRoundTrip()
    {
        var index = new SpatialIndex();
        Assert.Equal(64.0, index.BucketSize, "default bucket size");
        index.Insert(1, new Double3(1, 2, 3));
        index.Insert(2, new Double3(-100, 0, 5));
        Assert.Equal(2, index.Count, "count after inserts");
        Assert.True(index.Contains(1), "contains 1");
        Assert.True(index.TryGetPosition(2, out Double3 p2), "position 2");
        Assert.Equal(-100.0, p2.X, "x of 2");

        Assert.True(index.Update(1, new Double3(500, 0, 500)), "update existing");
        Assert.False(index.Update(99, Double3.Zero), "update missing");
        Assert.True(index.TryGetPosition(1, out Double3 p1), "position 1");
        Assert.Equal(500.0, p1.X, "x after update");

        Assert.True(index.Remove(1), "remove 1");
        Assert.False(index.Remove(1), "remove 1 again");
        Assert.False(index.Contains(1), "1 gone");
        Assert.True(index.Contains(2), "2 still present after swap-remove");
        Assert.Equal(1, index.Count, "count after remove");

        index.Clear();
        Assert.Equal(0, index.Count, "count after clear");
        Assert.False(index.Contains(2), "2 gone after clear");
    }

    [Test]
    public void DuplicateInsertThrows()
    {
        var index = new SpatialIndex();
        index.Insert(7, Double3.Zero);
        Assert.Throws<ArgumentException>(() => index.Insert(7, Double3.Zero));
    }

    [Test]
    public void RemoveMovesLastEntryCorrectly()
    {
        var index = new SpatialIndex(10);
        for (ulong i = 0; i < 20; i++)
        {
            index.Insert(i, new Double3(i, 0, 0));
        }

        for (ulong i = 0; i < 20; i += 2)
        {
            Assert.True(index.Remove(i), "remove even");
        }

        var res = new List<ulong>();
        index.QueryAabb(new Aabb(new Double3(-1, -1, -1), new Double3(100, 1, 1)), res);
        Assert.Equal(10, res.Count, "odd ids remain");
        for (int i = 0; i < res.Count; i++)
        {
            Assert.Equal((ulong)(2 * i + 1), res[i], "remaining id order");
        }

        Assert.True(index.Update(19, new Double3(-500, 0, 0)), "update moved entry");
        res.Clear();
        index.QueryAabb(new Aabb(new Double3(-1000, -1, -1), new Double3(-100, 1, 1)), res);
        Assert.Equal(1, res.Count, "moved entry found in new bucket");
        Assert.Equal(19UL, res[0], "moved entry id");
    }

    [Test]
    public void RadiusMatchesBruteForce()
    {
        var rng = new Random(12345);
        var pts = new Double3[5000];
        var index = new SpatialIndex();
        for (int i = 0; i < pts.Length; i++)
        {
            pts[i] = RandomPoint(rng, 1000);
            index.Insert((ulong)i, pts[i]);
        }

        var results = new List<ulong>();
        for (int q = 0; q < 200; q++)
        {
            Double3 c = RandomPoint(rng, 1000);
            double r = rng.NextDouble() * 300;
            results.Clear();
            index.QueryRadius(c, r, results);
            AssertSame(BruteRadius(pts, c, r), results, "radius query " + q);
        }
    }

    [Test]
    public void RadiusHandlesBucketBordersAndNegativeCoords()
    {
        var pts = new Double3[]
        {
            new Double3(0, 0, 0),
            new Double3(-0.0001, 0, -0.0001),
            new Double3(63.9999, 0, 63.9999),
            new Double3(64, 0, 64),
            new Double3(-64, 0, -64),
            new Double3(-64.0001, 0, 0),
        };
        var index = new SpatialIndex();
        for (int i = 0; i < pts.Length; i++)
        {
            index.Insert((ulong)i, pts[i]);
        }

        var results = new List<ulong>();
        index.QueryRadius(new Double3(0, 0, 0), 64.5, results);
        AssertSame(BruteRadius(pts, Double3.Zero, 64.5), results, "border radius");

        results.Clear();
        index.QueryAabb(new Aabb(new Double3(-64, 0, -64), new Double3(0, 1, 0)), results);
        AssertSame(BruteAabb(pts, new Aabb(new Double3(-64, 0, -64), new Double3(0, 1, 0))), results, "border aabb");
    }

    [Test]
    public void AabbMatchesBruteForce()
    {
        var rng = new Random(777);
        var pts = new Double3[5000];
        var index = new SpatialIndex(32);
        for (int i = 0; i < pts.Length; i++)
        {
            pts[i] = RandomPoint(rng, 800);
            index.Insert((ulong)i, pts[i]);
        }

        var results = new List<ulong>();
        for (int q = 0; q < 200; q++)
        {
            Double3 a = RandomPoint(rng, 800);
            Double3 b = RandomPoint(rng, 800);
            var box = new Aabb(Double3.Min(a, b), Double3.Max(a, b));
            results.Clear();
            index.QueryAabb(box, results);
            AssertSame(BruteAabb(pts, box), results, "aabb query " + q);
        }
    }

    [Test]
    public void QueriesAreDeterministicallyOrdered()
    {
        var index = new SpatialIndex();
        // Equal distances from the centre must be ordered by id.
        index.Insert(30, new Double3(10, 0, 0));
        index.Insert(10, new Double3(0, 0, 10));
        index.Insert(20, new Double3(-10, 0, 0));
        index.Insert(5, new Double3(1, 0, 0));

        var results = new List<ulong>();
        index.QueryRadius(Double3.Zero, 20, results);
        Assert.Equal(4, results.Count, "radius count");
        Assert.Equal(5UL, results[0], "nearest first");
        Assert.Equal(10UL, results[1], "tie broken by id 10");
        Assert.Equal(20UL, results[2], "tie broken by id 20");
        Assert.Equal(30UL, results[3], "tie broken by id 30");

        results.Clear();
        index.QueryAabb(new Aabb(new Double3(-20, -1, -20), new Double3(20, 1, 20)), results);
        AssertSame(new List<ulong> { 5, 10, 20, 30 }, results, "aabb sorted by id");
    }

    [Test]
    public void NearestReturnsKClosestWithinRadius()
    {
        var index = new SpatialIndex();
        for (ulong i = 0; i < 10; i++)
        {
            index.Insert(i, new Double3(i * 10.0, 0, 0));
        }

        var results = new List<ulong>();
        int n = index.Nearest(new Double3(0, 0, 0), 3, 1000, results);
        Assert.Equal(3, n, "returned count");
        Assert.Equal(0UL, results[0], "closest");
        Assert.Equal(1UL, results[1], "second");
        Assert.Equal(2UL, results[2], "third");

        results.Clear();
        index.Nearest(new Double3(0, 0, 0), 10, 25, results);
        Assert.Equal(3, results.Count, "limited by radius");

        results.Clear();
        Assert.Equal(0, index.Nearest(Double3.Zero, 0, 1000, results), "zero K");
    }

    [Test]
    public void NearestMatchesBruteForceK()
    {
        var rng = new Random(4242);
        var pts = new Double3[2000];
        var index = new SpatialIndex();
        for (int i = 0; i < pts.Length; i++)
        {
            pts[i] = RandomPoint(rng, 500);
            index.Insert((ulong)i, pts[i]);
        }

        var results = new List<ulong>();
        for (int q = 0; q < 50; q++)
        {
            Double3 c = RandomPoint(rng, 500);
            results.Clear();
            index.Nearest(c, 16, 250, results);
            List<ulong> all = BruteRadius(pts, c, 250);
            int k = Math.Min(16, all.Count);
            var expected = all.GetRange(0, k);
            AssertSame(expected, results, "nearest " + q);
        }
    }

    [Test]
    public void VerticalToleranceFiltersRadiusQueries()
    {
        var index = new SpatialIndex();
        index.Insert(1, new Double3(0, 0, 0));
        index.Insert(2, new Double3(0, 50, 0));
        index.VerticalTolerance = 10;
        var results = new List<ulong>();
        index.QueryRadius(Double3.Zero, 100, results);
        Assert.Equal(1, results.Count, "high entity filtered");
        Assert.Equal(1UL, results[0], "only same-level entity");
    }

    [Test]
    public void NegativeRadiusReturnsNothing()
    {
        var index = new SpatialIndex();
        index.Insert(1, Double3.Zero);
        var results = new List<ulong>();
        Assert.Equal(0, index.QueryRadius(Double3.Zero, -1, results), "negative radius");
        Assert.Equal(0, results.Count, "no results");
    }

    [Test]
    public void BucketVisitorIteratesBucketsAndStops()
    {
        var index = new SpatialIndex(64);
        index.Insert(1, new Double3(1, 0, 1));
        index.Insert(2, new Double3(2, 0, 2));
        index.Insert(3, new Double3(-1, 0, -1));
        index.BucketOf(new Double3(1, 0, 1), out int bx, out int bz);
        Assert.Equal(0, bx, "bucket x");
        Assert.Equal(0, bz, "bucket z");

        var count = new CountVisitor();
        Assert.True(index.ForEachInBucket(0, 0, ref count), "full iteration");
        Assert.Equal(2, count.Visited, "entries in bucket 0,0");

        var all = new CountVisitor();
        index.ForEachInBuckets(0, 0, 1, ref all);
        Assert.Equal(3, all.Visited, "square of buckets");

        var stop = new StopVisitor();
        Assert.False(index.ForEachInBucket(0, 0, ref stop), "stopped");
        Assert.Equal(1, stop.Visited, "stopped after first");
    }

    [Test]
    public void BucketOfUsesFloorForNegativeCoordinates()
    {
        var index = new SpatialIndex(64);
        index.BucketOf(new Double3(-0.5, 0, -64), out int bx, out int bz);
        Assert.Equal(-1, bx, "floor -0.5");
        Assert.Equal(-1, bz, "floor -64/64");
    }

    [Test]
    public void SteadyStateUpdatesAndQueriesDoNotAllocate()
    {
        // The update sequence is precomputed and replayed, so bucket occupancy during the measured
        // rounds is exactly what the warm-up already reached. Bucket creation and array growth are
        // amortised first-touch costs and are not steady-state work.
        const int n = 2000;
        var rng = new Random(99);
        var positions = new Double3[n];
        for (int i = 0; i < n; i++)
        {
            positions[i] = RandomPoint(rng, 500);
        }

        var index = new SpatialIndex();
        for (int i = 0; i < n; i++)
        {
            index.Insert((ulong)i, positions[i]);
        }

        var results = new List<ulong>(4096);
        using NoGcScope noGc = NoGcScope.Enter();
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < n; i++)
            {
                index.Update((ulong)i, positions[(i * 7 + round) % n]);
            }
        }

        for (int i = 0; i < n; i++)
        {
            index.Update((ulong)i, positions[i]);
        }

        for (int i = 0; i < 20; i++)
        {
            results.Clear();
            index.QueryRadius(Double3.Zero, 300, results);
            results.Clear();
            index.QueryAabb(new Aabb(new Double3(-200, -50, -200), new Double3(200, 50, 200)), results);
            results.Clear();
            index.Nearest(Double3.Zero, 8, 300, results);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int round = 0; round < 5; round++)
        {
            for (int i = 0; i < n; i++)
            {
                index.Update((ulong)i, positions[i]);
            }

            results.Clear();
            index.QueryRadius(Double3.Zero, 300, results);
            results.Clear();
            index.QueryAabb(new Aabb(new Double3(-200, -50, -200), new Double3(200, 50, 200)), results);
            results.Clear();
            index.Nearest(Double3.Zero, 8, 300, results);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated == 0, "steady-state allocated bytes: " + allocated);
    }
}
