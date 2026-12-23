using System;
using System.Collections.Generic;
using System.Threading;

namespace RedStrata.Core.Jobs;

/// <summary>State of one worker thread. Fields without a remark are touched only by that thread.</summary>
internal sealed class Worker
{
    public readonly JobScheduler Scheduler;
    public readonly int Index;

    /// <summary>One deque per priority.</summary>
    public readonly WorkDeque[] Deques;

    /// <summary>Released exactly once for every successful unpark by another thread.</summary>
    public readonly SemaphoreSlim Signal = new(0);

    public const int Awake = 0;
    public const int Asleep = 1;

    /// <summary><see cref="Asleep"/> while the worker is, or is about to be, asleep and not yet claimed by a waker. Shared.</summary>
    public int Parked;

    /// <summary>A deque of this length is swept for claimed entries that neither end exposes.</summary>
    private readonly int[] _sweepAt = [MinSweep, MinSweep, MinSweep];
    private readonly List<JobHandle> _unclaimed = [];
    private const int MinSweep = 64;

    public Thread? Thread;
    public int PickCount;
    public int PassedOverLow;
    public int Victim;

    /// <summary>Jobs this worker took from another worker's deque. Read by any thread.</summary>
    public long Steals;

    public Worker(JobScheduler scheduler, int index)
    {
        Scheduler = scheduler;
        Index = index;
        Victim = index;
        Deques = [new WorkDeque(), new WorkDeque(), new WorkDeque()];
    }

    public bool HasLocalWork() => Deques[0].Count > 0 || Deques[1].Count > 0 || Deques[2].Count > 0;

    /// <summary>
    /// Removes entries of already claimed jobs from both ends of the deques, so that a job that keeps scheduling children and
    /// waiting for them does not pile up entries. Claimed entries stuck between unclaimed ones are removed by rebuilding a
    /// deque once it has doubled since the last rebuild, which keeps its length below twice the unclaimed jobs plus a constant.
    /// </summary>
    /// <returns>
    /// The number of jobs that a rebuild took out and put back. Thieves could not see them in between, so the caller has to
    /// wake workers for them.
    /// </returns>
    public int DropClaimedEntries()
    {
        int republished = 0;
        for (int priority = 0; priority < Deques.Length; priority++)
        {
            WorkDeque deque = Deques[priority];
            while (deque.PeekNewest() is JobHandle { IsClaimed: true })
            {
                deque.Pop();
            }

            while (deque.PeekOldest(out long position) is JobHandle { IsClaimed: true })
            {
                deque.TryDrop(position);
            }

            if (deque.Count >= _sweepAt[priority])
            {
                republished += Sweep(deque);
                _sweepAt[priority] = Math.Max(MinSweep, 2 * deque.Count);
            }
        }

        return republished;
    }

    private int Sweep(WorkDeque deque)
    {
        while (deque.Pop() is JobHandle job)
        {
            if (!job.IsClaimed)
            {
                _unclaimed.Add(job);
            }
        }

        // Oldest first, which restores the order.
        for (int i = _unclaimed.Count - 1; i >= 0; i--)
        {
            deque.Push(_unclaimed[i]);
        }

        int count = _unclaimed.Count;
        _unclaimed.Clear();
        return count;
    }
}
