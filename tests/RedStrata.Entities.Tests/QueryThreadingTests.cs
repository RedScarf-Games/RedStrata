using System;
using System.Threading;
using RedStrata.Entities;
using RedStrata.Testing;

namespace RedStrata.Entities.Tests;

/// <summary>Systems of one parallel batch build queries on a fresh world at the same time.</summary>
public static class QueryThreadingTests
{
    private struct Tag<T> where T : unmanaged { public int Value; }

    [Test]
    public static void ParallelFirstUseOfQueriesIsSafe()
    {
        const int threads = 6;
        for (int round = 0; round < 300; round++)
        {
            var w = new EntityWorld();
            for (int i = 0; i < 20; i++)
            {
                Entity e = w.Create();
                w.Add(e, new Pos(i, 0));
                if ((i & 1) == 0) w.Add(e, new Vel(0, i));
            }

            var errors = new Exception?[threads];
            using var gate = new Barrier(threads);
            var workers = new Thread[threads];
            for (int t = 0; t < threads; t++)
            {
                int id = t;
                workers[t] = new Thread(() =>
                {
                    try
                    {
                        gate.SignalAndWait();
                        // One signature shared by all threads, then signatures and types first used here.
                        Assert.Equal(10, w.Query().With<Pos>().With<Vel>().Build().Count());
                        Assert.Equal(20, First(w, id).Count());
                        Assert.Equal(20, w.Query().With<Pos>().Without<Tag<ulong>>().Build().Count());
                    }
                    catch (Exception ex)
                    {
                        errors[id] = ex;
                    }
                });
                workers[t].Start();
            }
            foreach (Thread worker in workers) worker.Join();
            foreach (Exception? error in errors) Assert.True(error is null, error?.ToString() ?? "");

            // Every type registered by a race must still have its size: adding one must round-trip.
            Entity probe = w.Create();
            w.Add(probe, new Tag<byte> { Value = 7 });
            w.Add(probe, new Tag<double> { Value = 9 });
            Assert.Equal(7, w.Get<Tag<byte>>(probe).Value);
            Assert.Equal(9, w.Get<Tag<double>>(probe).Value);
        }
    }

    private static QueryView First(EntityWorld w, int id) => id switch
    {
        0 => w.Query().With<Pos>().Without<Tag<byte>>().Build(),
        1 => w.Query().With<Pos>().Without<Tag<short>>().Build(),
        2 => w.Query().With<Pos>().Without<Tag<int>>().Build(),
        3 => w.Query().With<Pos>().Without<Tag<long>>().Build(),
        4 => w.Query().With<Pos>().Without<Tag<float>>().Build(),
        _ => w.Query().With<Pos>().Without<Tag<double>>().Build(),
    };
}
