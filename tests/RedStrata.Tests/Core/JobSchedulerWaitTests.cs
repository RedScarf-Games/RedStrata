using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

/// <summary>Waiting, fairness and concurrent use of <see cref="JobScheduler"/>.</summary>
public sealed class JobSchedulerWaitTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [Test]
    public void WaitingWorkerRunsOnlyTheAwaitedJob()
    {
        using var jobs = new JobScheduler(1);
        using var queued = new ManualResetEventSlim(false);
        using var started = new ManualResetEventSlim(false);
        var order = new List<string>();
        JobHandle? target = null;
        int waiterThread = 0;
        int targetThread = 0;
        bool targetDone = false;
        JobHandle waiter = jobs.Schedule(() =>
        {
            waiterThread = Environment.CurrentManagedThreadId;
            started.Set();
            queued.Wait(Limit);
            target!.Wait();
            targetDone = target.IsCompleted;
            order.Add("waiter");
        });
        Assert.True(started.Wait(Limit));
        JobHandle unrelated = jobs.Schedule(() => order.Add("unrelated"), JobPriority.High);
        target = jobs.Schedule(() =>
        {
            targetThread = Environment.CurrentManagedThreadId;
            order.Add("target");
        }, JobPriority.Low);
        queued.Set();

        Assert.True(waiter.Wait(Limit));
        Assert.True(unrelated.Wait(Limit));
        Assert.Null(waiter.Error);
        Assert.True(targetDone);
        Assert.Equal(waiterThread, targetThread);
        Assert.SequenceEqual(new[] { "target", "waiter", "unrelated" }, order.ToArray());
    }

    [Test]
    public void TimedWaitOnAWorkerOnlyBlocks()
    {
        using var jobs = new JobScheduler(1);
        using var signal = new ManualResetEventSlim(false);
        bool polled = true;
        bool waited = true;
        JobHandle? child = null;
        JobHandle parent = jobs.Schedule(() =>
        {
            // The child needs what this job does after its wait, so running it inside the wait could never finish.
            child = jobs.Schedule(() => Assert.True(signal.Wait(Limit)));
            polled = child.Wait(TimeSpan.Zero);
            waited = child.Wait(TimeSpan.FromMilliseconds(20));
            signal.Set();
        });

        Assert.True(parent.Wait(Limit));
        Assert.True(child!.Wait(Limit));
        Assert.False(polled);
        Assert.False(waited);
        Assert.Null(child.Error);
    }

    [Test]
    public void SlidingWindowOfWaitsDoesNotPileUpEntries()
    {
        foreach (int pinned in new[] { 0, 1 })
        {
            using var jobs = new JobScheduler(1);
            int most = 0;
            int ran = 0;
            JobHandle parent = jobs.Schedule(() =>
            {
                // A job that is never waited for stays at the old end, in front of every entry that goes stale later.
                for (int i = 0; i < pinned; i++)
                {
                    jobs.Schedule(() => Interlocked.Increment(ref ran));
                }

                JobHandle previous = jobs.Schedule(() => Interlocked.Increment(ref ran));
                for (int i = 0; i < 100_000; i++)
                {
                    JobHandle next = jobs.Schedule(() => Interlocked.Increment(ref ran));
                    previous.Wait();
                    previous = next;
                    most = Math.Max(most, jobs.PendingCount);
                }

                previous.Wait();
            });

            Assert.True(parent.Wait(Limit));
            Assert.Null(parent.Error);
            Assert.True(most <= (pinned == 0 ? 2 : 80), $"pinned {pinned}: {most} entries");
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref ran) == 100_001 + pinned, Limit), "a job was lost");
        }
    }

    [Test]
    public void ParallelForBodyOfAnOutsiderRunsAJobThatDisposeDropped()
    {
        using var jobs = new JobScheduler(1);
        using var gate = Block(jobs);
        using var inBody = new ManualResetEventSlim(false);
        using var disposed = new ManualResetEventSlim(false);
        int ran = 0;
        JobHandle queued = jobs.Schedule(() => Interlocked.Increment(ref ran));
        var caller = new Thread(() => jobs.ParallelFor(2, i =>
        {
            if (i == 0)
            {
                inBody.Set();
                Assert.True(disposed.Wait(Limit));
                queued.Wait();
            }
        })) { IsBackground = true };
        caller.Start();
        Assert.True(inBody.Wait(Limit));

        var disposer = new Thread(jobs.Dispose);
        disposer.Start();
        Assert.True(SpinWait.SpinUntil(() => IsDisposed(jobs), Limit));
        gate.Set();
        Assert.True(disposer.Join(Limit));
        disposed.Set();

        Assert.True(caller.Join(Limit), "the ParallelFor never returned");
        Assert.Equal(1, ran);
    }

    private static bool IsDisposed(JobScheduler jobs)
    {
        try
        {
            jobs.Schedule(static () => { });
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    [Test]
    public void AwaitedJobOfAnotherPoolRunsOnTheWaiterAndSchedulesWhereItSays()
    {
        using var left = new JobScheduler(1, "rs-left");
        using var right = new JobScheduler(1, "rs-right");
        using var rightGate = Block(right);
        string? targetThread = null;
        string? forRightThread = null;
        string? forLeftThread = null;
        JobHandle? forRight = null;
        JobHandle? forLeft = null;
        JobHandle target = right.Schedule(() =>
        {
            targetThread = Thread.CurrentThread.Name;
            forRight = right.Schedule(() => forRightThread = Thread.CurrentThread.Name);
            forLeft = left.Schedule(() => forLeftThread = Thread.CurrentThread.Name);
        });
        JobHandle waiter = left.Schedule(() => target.Wait());

        Assert.True(waiter.Wait(Limit));
        Assert.Null(waiter.Error);
        Assert.True(forLeft!.Wait(Limit));
        Assert.False(forRight!.IsCompleted);
        rightGate.Set();
        Assert.True(forRight.Wait(Limit));

        Assert.Equal("rs-left-0", targetThread);
        Assert.Equal("rs-right-0", forRightThread);
        Assert.Equal("rs-left-0", forLeftThread);
    }

    /// <summary>P waits for K while J, queued before K, waits for P. Running J inside P's wait would never return.</summary>
    [Test]
    public void WaitDoesNotBuryTheWaitingJobUnderItsOwnWaiter()
    {
        for (int workers = 1; workers <= 4; workers++)
        {
            using var jobs = new JobScheduler(workers);
            var others = new List<ManualResetEventSlim>();
            for (int i = 1; i < workers; i++)
            {
                others.Add(Block(jobs));
            }

            using var queued = new ManualResetEventSlim(false);
            JobHandle? k = null;
            using var pStarted = new ManualResetEventSlim(false);
            JobHandle p = jobs.Schedule(() =>
            {
                pStarted.Set();
                queued.Wait(Limit);
                k!.Wait();
            });
            Assert.True(pStarted.Wait(Limit));
            JobHandle j = jobs.Schedule(() => p.Wait());
            k = jobs.Schedule(static () => { });
            queued.Set();

            Assert.True(p.Wait(Limit), $"{workers} workers: P is stuck");
            foreach (ManualResetEventSlim gate in others)
            {
                gate.Set();
            }

            Assert.True(j.Wait(Limit), $"{workers} workers: J is stuck");
            Assert.Null(p.Error);
            Assert.Null(j.Error);
        }
    }

    [Test]
    public void ManySiblingsWaitingForOneJobDoNotNestOnOneStack()
    {
        const int Count = 5_000;
        using var other = new JobScheduler(1);
        using var jobs = new JobScheduler(2);
        using var release = new ManualResetEventSlim(false);
        using var running = new ManualResetEventSlim(false);
        using var bothWaiting = new CountdownEvent(2);
        using var all = new CountdownEvent(Count);
        JobHandle target = other.Schedule(() =>
        {
            running.Set();
            release.Wait(Limit);
        });
        Assert.True(running.Wait(Limit));

        int started = 0;
        jobs.Schedule(() =>
        {
            for (int i = 0; i < Count; i++)
            {
                jobs.Schedule(() =>
                {
                    if (Interlocked.Increment(ref started) <= 2)
                    {
                        bothWaiting.Signal();
                    }

                    target.Wait();
                    all.Signal();
                });
            }
        });

        Assert.True(bothWaiting.Wait(Limit));

        // Time for a waiting worker to start another child, which it must not do. Passing does not depend on the pause.
        Thread.Sleep(100);
        int startedWhileHeld = Volatile.Read(ref started);
        release.Set();
        Assert.True(all.Wait(Limit));
        Assert.Equal(2, startedWhileHeld);
    }

    [Test]
    public void OlderLocalJobIsNotStarvedByARespawningJob() => RunStarvation(sharedJobs: 0);

    [Test]
    public void OlderLocalJobIsNotStarvedWhileTheSharedQueueIsAlsoBusy() => RunStarvation(sharedJobs: 5_000);

    [Test]
    public void WaitingForItselfThrows()
    {
        using var jobs = new JobScheduler(2);
        using var published = new ManualResetEventSlim(false);
        JobHandle? self = null;
        Exception? direct = null;
        bool timed = true;
        self = jobs.Schedule(() =>
        {
            published.Wait(Limit);
            timed = self!.Wait(TimeSpan.FromMilliseconds(1));
            try
            {
                self.Wait();
            }
            catch (InvalidOperationException exception)
            {
                direct = exception;
            }
        });
        published.Set();

        Assert.True(self.Wait(Limit));
        Assert.False(timed);
        Assert.NotNull(direct);
    }

    [Test]
    public void CycleThroughJobsOnOneStackThrowsInsteadOfHanging()
    {
        using var jobs = new JobScheduler(1);
        using var published = new ManualResetEventSlim(false);
        JobHandle? outer = null;
        JobHandle? inner = null;
        outer = jobs.Schedule(() =>
        {
            published.Wait(Limit);
            inner = jobs.Schedule(() => outer!.Wait());
            inner.Wait();
        });
        published.Set();

        Assert.True(outer.Wait(Limit));
        Assert.True(inner!.Error is InvalidOperationException);
        Assert.True(outer.Error is AggregateException);
    }

    [Test]
    public void VeryLongChainOfWaitsFailsInsteadOfOverflowingTheStack()
    {
        const int Length = 100_000;
        using var jobs = new JobScheduler(1);
        var chain = new JobHandle[Length];
        JobHandle root = jobs.Schedule(() =>
        {
            // The newest job is popped first and waits for the one before it, all the way down.
            for (int i = 0; i < Length; i++)
            {
                JobHandle? before = i == 0 ? null : chain[i - 1];
                chain[i] = jobs.Schedule(() =>
                {
                    try
                    {
                        before?.Wait();
                    }
                    catch (AggregateException)
                    {
                        // Passing failures up would nest thousands of them.
                    }
                });
            }

            chain[^1].Wait();
        });

        Assert.True(root.Wait(Limit));
        foreach (JobHandle link in chain)
        {
            Assert.True(link.Wait(Limit));
        }

        Assert.True(Array.Exists(chain, link => link.Error is InsufficientExecutionStackException));
    }

    [Test]
    public void JobRunByTryRunOneCanWaitForAJobWhileWorkersWaitForIt()
    {
        using var jobs = new JobScheduler(1);
        using var published = new ManualResetEventSlim(false);
        using var workerAbout = new ManualResetEventSlim(false);
        using var claimed = new ManualResetEventSlim(false);
        JobHandle? borrowed = null;
        JobHandle onWorker = jobs.Schedule(() =>
        {
            published.Wait(Limit);
            claimed.Wait(Limit);
            workerAbout.Set();
            borrowed!.Wait();
        });
        borrowed = jobs.Schedule(() =>
        {
            claimed.Set();
            workerAbout.Wait(Limit);
            jobs.Schedule(static () => { }).Wait();
        });
        published.Set();

        // The only worker is busy, so this thread gets the second job.
        bool ran = false;
        var caller = new Thread(() => ran = jobs.TryRunOne()) { IsBackground = true };
        caller.Start();

        Assert.True(caller.Join(Limit), "the borrowed job waits for a job that nobody will run");
        Assert.True(ran);
        Assert.True(onWorker.Wait(Limit));
        Assert.Null(borrowed.Error);
        Assert.Null(onWorker.Error);
    }

    [Test]
    public void ScheduleAndWaitLoopLeavesNoStaleEntries()
    {
        using var jobs = new JobScheduler(1);
        int left = -1;
        JobHandle parent = jobs.Schedule(() =>
        {
            for (int i = 0; i < 10_000; i++)
            {
                jobs.Schedule(static () => { }).Wait();
            }

            JobHandle first = jobs.Schedule(static () => { });
            JobHandle second = jobs.Schedule(static () => { });
            first.Wait();
            second.Wait();
            left = jobs.PendingCount;
        });

        Assert.True(parent.Wait(Limit));
        Assert.Null(parent.Error);
        Assert.Equal(0, left);
    }

    [Test]
    public void JobAwaitedWhileOtherWorkersStealItRunsOnce()
    {
        const int Rounds = 100_000;
        using var jobs = new JobScheduler(4);
        int[] runs = new int[Rounds];
        JobHandle parent = jobs.Schedule(() =>
        {
            for (int i = 0; i < Rounds; i++)
            {
                int index = i;
                jobs.Schedule(() => Interlocked.Increment(ref runs[index])).Wait();
            }
        });

        Assert.True(parent.Wait(Limit));
        Assert.Null(parent.Error);
        for (int i = 0; i < Rounds; i++)
        {
            Assert.Equal(1, Volatile.Read(ref runs[i]));
        }
    }

    [Test]
    public void StaleEntryDoesNotKeepTheJobStateAlive()
    {
        using var other = new JobScheduler(1);
        using var jobs = new JobScheduler(1);
        using var gate = Block(other);
        WeakReference state = ScheduleWithStateAndWaitOnAWorker(other, jobs);

        // The entry is still in the blocked pool's queue.
        Assert.Equal(1, other.PendingCount);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(state.IsAlive);

        gate.Set();
        Assert.True(other.Schedule(static () => { }).Wait(Limit));
        Assert.Equal(0, other.PendingCount);
    }

    [Test]
    public void ExternalThreadsShareParallelForWorkers()
    {
        using var jobs = new JobScheduler(4);
        var threads = new Thread[6];
        var failures = new int[threads.Length];
        for (int t = 0; t < threads.Length; t++)
        {
            int id = t;
            threads[t] = new Thread(() => failures[id] = RunParallelRounds(jobs, id, rounds: 400));
            threads[t].Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.True(thread.Join(Limit), "ParallelFor did not return");
        }

        foreach (int count in failures)
        {
            Assert.Equal(0, count);
        }
    }

    [Test]
    public void WorkersOfTwoPoolsAndOutsidersCanWaitForOneJob()
    {
        using var left = new JobScheduler(3);
        using var right = new JobScheduler(3);
        for (int round = 0; round < 500; round++)
        {
            int runs = 0;
            int spin = (int)(Hash64.Mix(1, round) % 4_000);
            JobHandle target = left.Schedule(() =>
            {
                Thread.SpinWait(spin);
                Interlocked.Increment(ref runs);
            });
            var waiters = new JobHandle[6];
            for (int i = 0; i < waiters.Length; i++)
            {
                waiters[i] = (i % 2 == 0 ? left : right).Schedule(() => target.Wait());
            }

            int woken = 0;
            var outsiders = new Thread[2];
            for (int i = 0; i < outsiders.Length; i++)
            {
                outsiders[i] = new Thread(() =>
                {
                    if (target.Wait(Limit))
                    {
                        Interlocked.Increment(ref woken);
                    }
                });
                outsiders[i].Start();
            }

            Assert.True(target.Wait(Limit));
            foreach (JobHandle waiter in waiters)
            {
                Assert.True(waiter.Wait(Limit), $"round {round}: a worker was not woken");
                Assert.Null(waiter.Error);
            }

            foreach (Thread outsider in outsiders)
            {
                Assert.True(outsider.Join(Limit));
            }

            Assert.Equal(outsiders.Length, woken);
            Assert.Equal(1, runs);
        }
    }

    [Test]
    public void SingleJobsWithGapsAreNotLost()
    {
        for (int workers = 1; workers <= 3; workers++)
        {
            using var jobs = new JobScheduler(workers);
            for (int round = 0; round < 3_000; round++)
            {
                ulong random = Hash64.Mix((ulong)workers, round);
                JobHandle handle = (random & 1) == 0
                    ? jobs.Schedule(static () => { })
                    : jobs.Schedule(() => jobs.Schedule(static () => Thread.SpinWait(20)).Wait());

                // A timed wait from outside does not help, so only a woken worker can finish the job.
                Assert.True(handle.Wait(Limit), $"{workers} workers, round {round}: lost wake-up");

                // Varying gaps put the next push at different points of the workers' way to sleep.
                Thread.SpinWait((int)((random >> 8) % 3_000));
            }
        }
    }

    [Test]
    public void ParallelForNestsBeyondTheSlotCount()
    {
        const int Depth = 200;
        using var jobs = new JobScheduler(3);
        int leaves = 0;
        void Recurse(int depth) => jobs.ParallelFor(2, i =>
        {
            if (i == 0 && depth > 0)
            {
                Recurse(depth - 1);
            }
            else
            {
                Interlocked.Increment(ref leaves);
            }
        });

        JobHandle handle = jobs.Schedule(() => Recurse(Depth));

        Assert.True(handle.Wait(Limit));
        Assert.Null(handle.Error);
        Assert.Equal(Depth + 2, leaves);

        // Every slot has been released again.
        int visited = 0;
        jobs.ParallelFor(9, _ => Interlocked.Increment(ref visited));
        Assert.Equal(9, visited);
    }

    [Test]
    public void ParallelForOnTheCallerAloneThrowsTheSameException()
    {
        using var jobs = new JobScheduler(1);
        AggregateException error = Assert.Throws<AggregateException>(
            () => jobs.ParallelFor(3, static _ => throw new InvalidOperationException("boom")));
        Assert.True(error.InnerException is InvalidOperationException);

        error = Assert.Throws<AggregateException>(
            () => jobs.ParallelFor(1, static _ => throw new InvalidOperationException("boom")));
        Assert.True(error.InnerException is InvalidOperationException);
    }

    [Test]
    public void DisposeFromAJobDoesNotWaitForItsOwnThread()
    {
        var jobs = new JobScheduler(3);
        var watch = new Stopwatch();
        JobHandle handle = jobs.Schedule(() =>
        {
            watch.Start();
            jobs.Dispose();
            watch.Stop();
        });

        Assert.True(handle.Wait(Limit));
        Assert.Null(handle.Error);

        // Joining the own thread would take the full 2 s join timeout.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"Dispose took {watch.Elapsed.TotalMilliseconds} ms");
    }

    private static void RunStarvation(int sharedJobs)
    {
        using var jobs = new JobScheduler(1);
        using var oldRan = new ManualResetEventSlim(false);
        using var done = new ManualResetEventSlim(false);
        int jobsRun = 0;
        int jobsRunBeforeOld = -1;
        Action respawn = null!;
        respawn = () =>
        {
            if (++jobsRun < 100_000 && !oldRan.IsSet)
            {
                jobs.Schedule(respawn);
            }
            else
            {
                done.Set();
            }
        };

        using (var gate = Block(jobs))
        {
            jobs.Schedule(() =>
            {
                jobs.Schedule(() =>
                {
                    jobsRunBeforeOld = jobsRun;
                    oldRan.Set();
                });
                jobs.Schedule(respawn);
            });
            for (int i = 0; i < sharedJobs; i++)
            {
                jobs.Schedule(() => jobsRun++);
            }

            gate.Set();
            Assert.True(done.Wait(Limit));
        }

        Assert.True(oldRan.IsSet, "the older local job never ran");
        Assert.InRange(jobsRunBeforeOld, 0, 250);
    }

    /// <summary>Returns the number of rounds that broke a promise of ParallelFor.</summary>
    private static int RunParallelRounds(JobScheduler jobs, int caller, int rounds)
    {
        int failures = 0;
        for (int round = 0; round < rounds; round++)
        {
            ulong random = Hash64.Mix((ulong)caller, round);
            int count = 2 + (int)(random % 10);
            bool fails = (random >> 8) % 8 == 0;
            var hits = new int[count];
            bool returned = false;
            int late = 0;
            bool threw = false;
            try
            {
                jobs.ParallelFor(count, i =>
                {
                    if (Volatile.Read(ref returned))
                    {
                        Interlocked.Increment(ref late);
                    }

                    Interlocked.Increment(ref hits[i]);
                    Thread.SpinWait((int)((random >> 16) % 200));
                    if (fails && i == 1)
                    {
                        throw new InvalidOperationException();
                    }

                    if (Volatile.Read(ref returned))
                    {
                        Interlocked.Increment(ref late);
                    }
                });
            }
            catch (AggregateException)
            {
                threw = true;
            }

            Volatile.Write(ref returned, true);
            bool exact = true;
            foreach (int hit in hits)
            {
                exact &= fails ? hit <= 1 : hit == 1;
            }

            if (!exact || threw != fails || Volatile.Read(ref late) != 0)
            {
                failures++;
            }
        }

        return failures;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ScheduleWithStateAndWaitOnAWorker(JobScheduler target, JobScheduler waiter)
    {
        var state = new byte[1024];
        JobHandle job = target.Schedule(static _ => { }, state);
        Assert.True(waiter.Schedule(() => job.Wait()).Wait(Limit));
        return new WeakReference(state);
    }

    /// <summary>Occupies one worker until the returned event is set, and returns only once it does.</summary>
    private static ManualResetEventSlim Block(JobScheduler jobs)
    {
        var gate = new ManualResetEventSlim(false);
        var started = new ManualResetEventSlim(false);
        jobs.Schedule(() =>
        {
            started.Set();
            gate.Wait(Limit);
        });
        Assert.True(started.Wait(Limit), "no worker took the blocking job");
        return gate;
    }
}
