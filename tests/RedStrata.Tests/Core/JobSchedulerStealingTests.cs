using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class JobSchedulerStealingTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    [Test]
    public void LocalJobsOfABlockedWorkerAreStolen()
    {
        using var jobs = new JobScheduler(3);
        using var childrenDone = new CountdownEvent(100);
        using var release = new ManualResetEventSlim(false);
        JobHandle parent = jobs.Schedule(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                jobs.Schedule(() => childrenDone.Signal());
            }

            release.Wait(Limit);
        });

        // The parent does not return or help, so only other workers can run what is in its deque.
        bool stolen = childrenDone.Wait(Limit);
        release.Set();
        Assert.True(stolen, "children were not stolen");
        Assert.True(parent.Wait(Limit));
        Assert.True(jobs.StealCount >= 100);
    }

    [Test]
    public void WaitForChildOnSingleWorkerDoesNotDeadlock()
    {
        using var jobs = new JobScheduler(1);
        int result = 0;
        JobHandle parent = jobs.Schedule(() =>
        {
            JobHandle child = jobs.Schedule(() =>
            {
                jobs.Schedule(() => Interlocked.Add(ref result, 1), JobPriority.Low).Wait();
                Interlocked.Add(ref result, 10);
            });
            child.Wait();
            Interlocked.Add(ref result, 100);
        });

        Assert.True(parent.Wait(Limit), "parent did not finish");
        Assert.Null(parent.Error);
        Assert.Equal(111, result);
    }

    [Test]
    public void SleepingWaiterIsWokenByCompletionAndByTimeout()
    {
        using var other = new JobScheduler(1);
        using var jobs = new JobScheduler(1);
        using var release = new ManualResetEventSlim(false);
        using var slowStarted = new ManualResetEventSlim(false);
        JobHandle slow = other.Schedule(() =>
        {
            slowStarted.Set();
            release.Wait(Limit);
        });

        // Once it runs elsewhere the waiter cannot claim it, so it really sleeps.
        Assert.True(slowStarted.Wait(Limit));
        bool early = true;
        bool late = false;
        JobHandle waiter = jobs.Schedule(() =>
        {
            early = slow.Wait(TimeSpan.FromMilliseconds(50));
            late = slow.Wait(Limit);
        });

        Thread.Sleep(200);
        release.Set();

        Assert.True(waiter.Wait(Limit));
        Assert.False(early);
        Assert.True(late);
    }

    [Test]
    public void EveryJobRunsExactlyOnce() => Stress(rounds: 5, producers: 4, parents: 100, children: 20);

    [Test(Category = "slow")]
    public void EveryJobRunsExactlyOnceUnderLongStress() => Stress(rounds: 200, producers: 8, parents: 200, children: 50);

    [Test]
    public void InjectedJobsKeepSubmissionOrder()
    {
        using var jobs = new JobScheduler(1);
        var order = new List<int>();
        var handles = new JobHandle[500];
        using var gate = Block(jobs);
        for (int i = 0; i < handles.Length; i++)
        {
            int index = i;
            handles[i] = jobs.Schedule(() => order.Add(index));
        }

        Assert.Equal(500, jobs.PendingCount);
        gate.Set();
        Assert.True(handles[^1].Wait(Limit));

        for (int i = 0; i < handles.Length; i++)
        {
            Assert.Equal(i, order[i]);
        }
    }

    [Test]
    public void HigherPriorityRunsFirstAcrossSources()
    {
        using var jobs = new JobScheduler(1);
        var order = new List<string>();
        using var queued = new ManualResetEventSlim(false);
        using var started = new ManualResetEventSlim(false);
        using var done = new CountdownEvent(6);
        void Add(string name, JobPriority priority) => jobs.Schedule(() =>
        {
            order.Add(name);
            done.Signal();
        }, priority);

        jobs.Schedule(() =>
        {
            Add("local low", JobPriority.Low);
            Add("local normal", JobPriority.Normal);
            Add("local high", JobPriority.High);
            started.Set();
            queued.Wait(Limit);
        });
        Assert.True(started.Wait(Limit));
        Add("shared low", JobPriority.Low);
        Add("shared normal", JobPriority.Normal);
        Add("shared high", JobPriority.High);
        queued.Set();

        Assert.True(done.Wait(Limit));
        Assert.SequenceEqual(
            new[] { "local high", "shared high", "local normal", "shared normal", "local low", "shared low" },
            order.ToArray());
    }

    [Test]
    public void HighJobInABlockedWorkersDequeIsTakenBeforeNormal()
    {
        using var jobs = new JobScheduler(2);
        var order = new List<string>();
        using var release = new ManualResetEventSlim(false);
        using var started = new ManualResetEventSlim(false);
        using var done = new CountdownEvent(2);
        using var gate = Block(jobs);
        jobs.Schedule(() =>
        {
            jobs.Schedule(() =>
            {
                lock (order)
                {
                    order.Add("high");
                }

                done.Signal();
            }, JobPriority.High);
            started.Set();
            release.Wait(Limit);
        });
        Assert.True(started.Wait(Limit));
        jobs.Schedule(() =>
        {
            lock (order)
            {
                order.Add("normal");
            }

            done.Signal();
        });
        gate.Set();

        bool finished = done.Wait(Limit);
        release.Set();
        Assert.True(finished);
        Assert.SequenceEqual(new[] { "high", "normal" }, order.ToArray());
    }

    [Test]
    public void LowJobIsNotStarvedByConstantNormalLoad()
    {
        using var jobs = new JobScheduler(1);
        using var lowRan = new ManualResetEventSlim(false);
        int normals = 0;
        int normalsBeforeLow = -1;
        Action spawn = null!;
        spawn = () =>
        {
            // Each normal job queues its successor, so there is always a normal job until the low one has run.
            if (++normals < 100_000 && !lowRan.IsSet)
            {
                jobs.Schedule(spawn);
            }
        };

        using (var gate = Block(jobs))
        {
            jobs.Schedule(spawn);
            jobs.Schedule(() =>
            {
                normalsBeforeLow = normals;
                lowRan.Set();
            }, JobPriority.Low);
            gate.Set();
            Assert.True(lowRan.Wait(Limit));
        }

        Assert.InRange(normalsBeforeLow, 1, 64);
    }

    [Test]
    public void DisposeWhileBusyDropsQueuedJobs()
    {
        var jobs = new JobScheduler(2);
        using var started = new CountdownEvent(2);
        using var release = new ManualResetEventSlim(false);
        int ran = 0;
        var running = new JobHandle[2];
        for (int i = 0; i < running.Length; i++)
        {
            running[i] = jobs.Schedule(() =>
            {
                JobHandle child = jobs.Schedule(static () => { });
                started.Signal();
                release.Wait(Limit);

                // A job can still finish a wait for its child while the pool stops.
                child.Wait();
            });
        }

        Assert.True(started.Wait(Limit));
        JobHandle queued = jobs.Schedule(() => Interlocked.Increment(ref ran));
        var disposer = new Thread(jobs.Dispose);
        disposer.Start();

        // Scheduling starts to throw once the pool is stopping; only then may the blocked jobs go on.
        bool stopping = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    jobs.Schedule(() => Interlocked.Increment(ref ran));
                    Thread.Yield();
                    return false;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
            },
            Limit);
        release.Set();
        Assert.True(stopping);
        Assert.True(disposer.Join(Limit));

        Assert.True(running[0].IsCompleted);
        Assert.True(running[1].IsCompleted);
        Assert.False(queued.IsCompleted);
        Assert.Equal(0, ran);
    }

    [Test]
    public void ParallelForNestsAtAnyDepth()
    {
        using var jobs = new JobScheduler(3);
        int leaves = 0;
        void Recurse(int depth) => jobs.ParallelFor(3, _ =>
        {
            if (depth == 0)
            {
                Interlocked.Increment(ref leaves);
            }
            else
            {
                Recurse(depth - 1);
            }
        });

        JobHandle handle = jobs.Schedule(() => Recurse(5));

        Assert.True(handle.Wait(Limit));
        Assert.Null(handle.Error);
        Assert.Equal(729, leaves);
    }

    [Test]
    public void ParallelForDoesNotWaitForHelpersThatCannotStart()
    {
        using var jobs = new JobScheduler(2);
        using var first = Block(jobs);
        using var second = Block(jobs);
        int visited = 0;

        jobs.ParallelFor(100, _ => visited++);

        Assert.Equal(100, visited);
        first.Set();
        second.Set();
    }

    [Test]
    public void ParallelForRethrowsFirstException()
    {
        using var jobs = new JobScheduler(3);
        for (int round = 0; round < 100; round++)
        {
            AggregateException error = Assert.Throws<AggregateException>(() => jobs.ParallelFor(50, static i =>
            {
                if (i % 7 == 3)
                {
                    throw new InvalidOperationException("boom");
                }
            }));
            Assert.True(error.InnerException is InvalidOperationException);
        }

        // The slots are reusable after failures.
        int visited = 0;
        jobs.ParallelFor(50, _ => Interlocked.Increment(ref visited));
        Assert.Equal(50, visited);
    }

    [Test]
    public void ParallelForWithCachedBodyDoesNotAllocateAfterWarmUp()
    {
        using var jobs = new JobScheduler(3);
        ParallelBody body = static _ => Thread.SpinWait(50);
        for (int i = 0; i < 2_000; i++)
        {
            jobs.ParallelFor(8, body);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2_000; i++)
        {
            jobs.ParallelFor(8, body);
        }

        // The runtime may still create a wait object lazily for a slot that blocks for the first time; per-call garbage would be
        // at least tens of kilobytes here.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0L, 512L);
    }

    [Test]
    public void TwoSchedulersCanCallEachOther()
    {
        using var left = new JobScheduler(1, "rs-left");
        using var right = new JobScheduler(1, "rs-right");
        int result = 0;
        var roots = new JobHandle[20];
        for (int i = 0; i < roots.Length; i++)
        {
            JobScheduler home = i % 2 == 0 ? left : right;
            JobScheduler away = i % 2 == 0 ? right : left;
            roots[i] = home.Schedule(() =>
            {
                away.Schedule(() => home.Schedule(() => Interlocked.Increment(ref result)).Wait()).Wait();
                away.ParallelFor(4, _ => home.ParallelFor(4, _ => Interlocked.Increment(ref result)));
            });
        }

        foreach (JobHandle root in roots)
        {
            Assert.True(root.Wait(Limit), "schedulers deadlocked");
            Assert.Null(root.Error);
        }

        Assert.Equal(20 * 17, result);
    }

    [Test]
    public void IdleWorkersUseAlmostNoCpu()
    {
        using var jobs = new JobScheduler(4, "rs-idle");
        jobs.ParallelFor(1_000, static _ => { });
        jobs.Schedule(static () => { }).Wait();
        Thread.Sleep(200);
        using Process process = Process.GetCurrentProcess();
        TimeSpan before = process.TotalProcessorTime;

        Thread.Sleep(1_000);
        process.Refresh();
        TimeSpan used = process.TotalProcessorTime - before;

        // Four spinning workers would use about 4 s. The margin covers the rest of the test process.
        Assert.True(used < TimeSpan.FromMilliseconds(500), $"used {used.TotalMilliseconds} ms of CPU while idle");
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

    private static void Stress(int rounds, int producers, int parents, int children)
    {
        using var jobs = new JobScheduler(4);
        var runs = new int[producers * parents * (children + 1)];
        for (int round = 0; round < rounds; round++)
        {
            Array.Clear(runs);
            using var done = new CountdownEvent(runs.Length);
            var threads = new Thread[producers];
            for (int p = 0; p < producers; p++)
            {
                int producer = p;
                threads[p] = new Thread(() =>
                {
                    for (int i = 0; i < parents; i++)
                    {
                        int first = ((producer * parents) + i) * (children + 1);
                        bool wait = i % 3 == 0;
                        jobs.Schedule(() =>
                        {
                            JobHandle? last = null;
                            for (int c = 1; c <= children; c++)
                            {
                                int slot = first + c;
                                last = jobs.Schedule(() =>
                                {
                                    Interlocked.Increment(ref runs[slot]);
                                    done.Signal();
                                }, (JobPriority)(slot % 3));
                            }

                            if (wait)
                            {
                                last!.Wait();
                            }

                            Interlocked.Increment(ref runs[first]);
                            done.Signal();
                        }, (JobPriority)(i % 3));

                        if (i % 16 == 0)
                        {
                            Thread.Yield();
                        }
                    }
                });
                threads[p].Start();
            }

            foreach (Thread thread in threads)
            {
                thread.Join();
            }

            Assert.True(done.Wait(Limit), $"round {round}: {done.CurrentCount} jobs never ran");
            foreach (int count in runs)
            {
                Assert.Equal(1, count);
            }
        }
    }
}
