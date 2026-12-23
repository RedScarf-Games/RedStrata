using System;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class JobSchedulerDisposeTests
{
    [Test(Category = "slow")]
    public void DisposeWithJobOutlastingJoinTimeoutDoesNotCrash()
    {
        var jobs = new JobScheduler(1);
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        JobHandle handle = jobs.Schedule(() =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        });
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

        jobs.Dispose(); // join times out after 2 s while the job is still running
        release.Set();
        Assert.True(handle.Wait(TimeSpan.FromSeconds(10)));
        Thread.Sleep(200); // worker loops back to the signal; must exit cleanly instead of throwing
        jobs.Dispose(); // idempotent
    }

    [Test]
    public void DisposeIsIdempotentAndRejectsNewWork()
    {
        var jobs = new JobScheduler(2);
        jobs.Dispose();
        jobs.Dispose();
        Assert.Throws<ObjectDisposedException>(() => jobs.Schedule(() => { }));
    }
}
