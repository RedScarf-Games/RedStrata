using System;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class JobNestingTests
{
    [Test]
    public void NestedParallelForOnEveryWorkerFinishes()
    {
        var jobs = new JobScheduler(2, "rs-nest");
        using var bothInside = new Barrier(2);
        int visited = 0;
        ParallelBody inner = _ =>
        {
            Thread.Sleep(1);
            Interlocked.Increment(ref visited);
        };
        Action<object?> outer = _ =>
        {
            bothInside.SignalAndWait(TimeSpan.FromSeconds(10));
            jobs.ParallelFor(8, inner);
        };

        JobHandle first = jobs.Schedule(outer);
        JobHandle second = jobs.Schedule(outer);

        Assert.True(first.Wait(TimeSpan.FromSeconds(10)), "first nested ParallelFor did not finish");
        Assert.True(second.Wait(TimeSpan.FromSeconds(10)), "second nested ParallelFor did not finish");
        Assert.Equal(16, Volatile.Read(ref visited));
        jobs.Dispose();
    }
}
