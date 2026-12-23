using System;
using System.Collections.Concurrent;
using System.Threading;

namespace RedStrata.Core.Jobs;

public enum JobPriority
{
    /// <summary>Latency-sensitive work: replication encoding, near chunk meshing.</summary>
    High = 0,
    Normal = 1,
    /// <summary>Background work: far LOD, prefetch, compaction.</summary>
    Low = 2,
}

/// <summary>Body of a data-parallel loop.</summary>
public delegate void ParallelBody(int index);

/// <summary>
/// Fixed pool of work-stealing worker threads with three priorities. Engine code schedules CPU work here instead of using the
/// .NET thread pool, so servers can run many instances with their own limits.
/// <para>
/// Jobs scheduled from one of this pool's workers go to that worker's deque (the owner takes the newest, others steal the
/// oldest). Jobs from any other thread go to a FIFO queue per priority, so their submission order is kept.
/// </para>
/// <para>
/// A worker takes no job of a lower priority while it can see one of a higher priority in its deque, the shared queue or another
/// worker's deque; <see cref="ParallelFor"/> helpers count as high priority. To keep <see cref="JobPriority.Low"/> moving under
/// a constant normal load, a worker that has started 32 normal jobs looks for a low job before the next normal one. Constant
/// high priority load still delays low jobs. Every 61st job a worker starts with an oldest job, of the shared queue or of its
/// own deque in turn, so jobs that keep spawning local jobs do not starve older ones.
/// </para>
/// <para>
/// A job is claimed by exactly one thread before it runs. <see cref="JobHandle.Wait()"/> uses this: a worker claims and runs the
/// job it waits for if nobody has started it, and blocks otherwise. It never runs anything else, so the stack of a thread only
/// holds jobs that wait for each other, and waits without a timeout cannot deadlock unless they form a cycle. Timed waits only
/// block.
/// </para>
/// </summary>
public sealed class JobScheduler : IDisposable
{
    private const int PriorityCount = 3;
    private const int LowAfterNormal = 32;
    private const int OldestFirstInterval = 61;
    private const int ParallelSlots = 64;
    private const int SpinsBeforeSleep = 10;

    /// <summary>
    /// The worker running on this thread. <see cref="JobHandle.Wait()"/> has to find it without knowing any scheduler, and a
    /// handle may belong to a different one than the waiting worker, so the answer has to hang off the thread itself. Each thread
    /// only sees its own value and the worker names its scheduler, so schedulers do not mix.
    /// </summary>
    [ThreadStatic]
    private static Worker? t_worker;

    /// <summary>
    /// Depth of jobs (<see cref="TryRunOne"/>) and <see cref="ParallelFor"/> bodies that this thread is running as a caller; only
    /// read on threads that are no worker. Such code must claim what it waits for like a job on a worker, or the awaited job
    /// could stay unrun for good: behind workers that wait for this thread, or dropped by <see cref="Dispose"/>.
    /// </summary>
    [ThreadStatic]
    private static int t_callerRuns;

    private readonly ConcurrentQueue<JobHandle>[] _shared = [new(), new(), new()];
    private readonly ParallelBatch[] _batches = new ParallelBatch[ParallelSlots];
    private readonly Worker[] _workers;
    private int _openBatches;
    private int _parkedCount;
    private volatile bool _stopping;

    public JobScheduler(int workerCount, string name = "rs-job")
    {
        if (workerCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount));
        }

        for (int i = 0; i < _batches.Length; i++)
        {
            _batches[i] = new ParallelBatch();
        }

        _workers = new Worker[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            _workers[i] = new Worker(this, i);
        }

        // Threads start only once every worker exists, because each one steals from all the others.
        for (int i = 0; i < workerCount; i++)
        {
            Worker worker = _workers[i];
            worker.Thread = new Thread(() => RunWorker(worker))
            {
                Name = $"{name}-{i}",
                IsBackground = true,
            };
            worker.Thread.Start();
        }
    }

    /// <summary>A sensible default that leaves a core for the main thread.</summary>
    public static int DefaultWorkerCount => Math.Clamp(Environment.ProcessorCount - 1, 1, 16);

    public int WorkerCount => _workers.Length;

    /// <summary>
    /// Number of queue entries, an estimate while other threads are working. These are the jobs that have not started, plus
    /// entries of jobs that a waiting thread has claimed and run and that no worker has discarded yet. A waiting worker keeps
    /// such entries in its own deques few. Entries in the shared queues (scheduled from outside this pool's workers) and in
    /// another worker's deque stay until a worker takes them, so they add up while all workers are busy.
    /// </summary>
    public int PendingCount
    {
        get
        {
            int count = 0;
            foreach (ConcurrentQueue<JobHandle> queue in _shared)
            {
                count += queue.Count;
            }

            foreach (Worker worker in _workers)
            {
                foreach (WorkDeque deque in worker.Deques)
                {
                    count += deque.Count;
                }
            }

            return count;
        }
    }

    /// <summary>Number of jobs that workers have taken from each other's deques since the pool started.</summary>
    public long StealCount
    {
        get
        {
            long count = 0;
            foreach (Worker worker in _workers)
            {
                count += Volatile.Read(ref worker.Steals);
            }

            return count;
        }
    }

    /// <summary>True where a wait may run the awaited job: on a worker, or inside a job.</summary>
    internal static bool MayRunWhileWaiting => t_worker is not null || t_callerRuns > 0;

    public JobHandle Schedule(Action<object?> work, object? state = null, JobPriority priority = JobPriority.Normal)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_stopping, this);
        if ((uint)priority >= PriorityCount)
        {
            throw new ArgumentOutOfRangeException(nameof(priority));
        }

        var handle = new JobHandle(work, state);
        Worker? current = t_worker;
        if (current?.Scheduler == this)
        {
            current.Deques[(int)priority].Push(handle);
        }
        else
        {
            _shared[(int)priority].Enqueue(handle);
        }

        // The job must be visible before the parked count is read. A worker going to sleep does the reverse (count first, then
        // one more look for work), both with full fences, so at least one side sees the other and no wake-up is lost.
        // No test fails without this fence; do not remove it because a run is green.
        Interlocked.MemoryBarrier();
        WakeForWork(1);
        return handle;
    }

    public JobHandle Schedule(Action work, JobPriority priority = JobPriority.Normal) =>
        Schedule(static s => ((Action)s!).Invoke(), work, priority);

    /// <summary>
    /// Runs <paramref name="body"/> for every index in [0, count) and returns when all of them have finished. The caller claims
    /// indices itself and idle workers join in; it never waits for a worker that has not joined, so it is safe to nest and to call
    /// from any thread. The first exception stops further claims and is rethrown as an <see cref="AggregateException"/>, also
    /// when the loop runs on the caller alone.
    /// </summary>
    /// <param name="count">Number of indices.</param>
    /// <param name="body">Called once per index, concurrently.</param>
    /// <param name="minBatch">Limits helpers to one per this many indices, the caller included.</param>
    public void ParallelFor(int count, ParallelBody body, int minBatch = 1)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (count <= 0)
        {
            return;
        }

        minBatch = Math.Max(1, minBatch);
        int helpers = Math.Min(_workers.Length, (int)(((long)count + minBatch - 1) / minBatch) - 1);
        Exception? error;

        // The bodies this thread runs may claim what they wait for. Neither path lets an exception of a body escape.
        if (helpers > 0)
        {
            ObjectDisposedException.ThrowIf(_stopping, this);
        }

        t_callerRuns++;
        if (helpers <= 0)
        {
            error = RunOnCaller(count, body);
        }
        else
        {
            ParallelBatch? batch = null;
            foreach (ParallelBatch candidate in _batches)
            {
                if (candidate.TryAcquire())
                {
                    batch = candidate;
                    break;
                }
            }

            if (batch is null)
            {
                // Every slot is taken (very deep nesting or many callers).
                error = RunOnCaller(count, body);
            }
            else
            {
                Interlocked.Increment(ref _openBatches);
                batch.Open(body, count, helpers);
                WakeForWork(helpers);
                batch.Run();
                error = batch.Close();
                Interlocked.Decrement(ref _openBatches);
            }
        }

        t_callerRuns--;
        if (error is not null)
        {
            throw new AggregateException("Parallel job failed.", error);
        }
    }

    private static Exception? RunOnCaller(int count, ParallelBody body)
    {
        try
        {
            for (int i = 0; i < count; i++)
            {
                body(i);
            }
        }
        catch (Exception exception)
        {
            return exception;
        }

        return null;
    }

    /// <summary>
    /// Runs one queued job on the calling thread, highest priority first. Useful when waiting on the main thread. Inside a job it
    /// puts an unrelated job on top of the current one, which deadlocks if that job waits for the current one (its wait then
    /// throws); wait with <see cref="JobHandle.Wait()"/> instead.
    /// </summary>
    public bool TryRunOne()
    {
        Worker? current = t_worker;
        if (current?.Scheduler != this)
        {
            current = null;
        }

        for (int priority = 0; priority < PriorityCount; priority++)
        {
            while (true)
            {
                JobHandle? job = current?.Deques[priority].Pop() as JobHandle;
                if (job is null && !_shared[priority].TryDequeue(out job))
                {
                    job = StealFor(current, priority);
                }

                if (job is null)
                {
                    break;
                }

                if (!job.TryClaim())
                {
                    continue;
                }

                // Execute catches everything the job throws.
                t_callerRuns++;
                job.Execute();
                t_callerRuns--;

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Stops the workers. Jobs still queued (not started) are dropped and their handles never complete, unless a worker thread
    /// or a job or <see cref="ParallelFor"/> body waits for one without a timeout, which then runs it. A worker that is still inside a job after 2 s is abandoned (background
    /// thread) and exits after that job. May be called from a job, whose own thread is then not waited for.
    /// </summary>
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;

        // Same pairing as in Schedule: a worker about to sleep either sees _stopping or is seen as parked here.
        // No test can force this race.
        Interlocked.MemoryBarrier();
        foreach (Worker worker in _workers)
        {
            Wake(worker);
        }

        foreach (Worker worker in _workers)
        {
            if (worker.Thread != Thread.CurrentThread)
            {
                worker.Thread!.Join(TimeSpan.FromSeconds(2));
            }
        }

        // The semaphores are intentionally not disposed: an abandoned worker or a late job completion may still use them.
    }

    /// <summary>Discards entries of claimed jobs from the deques of the current worker, if this is one.</summary>
    internal static void DropClaimedEntries()
    {
        if (t_worker is Worker worker && worker.DropClaimedEntries() is int republished and > 0)
        {
            // A worker may have gone to sleep while the rebuilt deque looked empty.
            Interlocked.MemoryBarrier();
            worker.Scheduler.WakeForWork(republished);
        }
    }

    /// <summary>Wakes the worker if it is parked and nobody else has claimed the wake-up.</summary>
    private void Wake(Worker worker)
    {
        if (TryUnpark(worker))
        {
            worker.Signal.Release();
        }
    }

    private void RunWorker(Worker worker)
    {
        t_worker = worker;
        var spinner = new SpinWait();
        while (!_stopping)
        {
            if (TryRunAsWorker(worker))
            {
                spinner.Reset();
            }
            else if (spinner.Count < SpinsBeforeSleep)
            {
                // A short spin avoids a sleep and wake-up between jobs that arrive microseconds apart.
                spinner.SpinOnce(sleep1Threshold: -1);
            }
            else
            {
                Park(worker);
                spinner.Reset();
            }
        }
    }

    private bool TryRunAsWorker(Worker worker)
    {
        // Now and then an oldest job goes first, so jobs that keep spawning local jobs cannot starve it.
        bool fair = worker.PickCount % OldestFirstInterval == OldestFirstInterval - 1;
        if (TryHelpParallel())
        {
            return true;
        }

        JobHandle? job = Take(worker, (int)JobPriority.High, fair);
        if (job is null)
        {
            bool lowTurn = worker.PassedOverLow >= LowAfterNormal;
            if (lowTurn)
            {
                worker.PassedOverLow = 0;
                job = Take(worker, (int)JobPriority.Low, fair);
            }

            if (job is null)
            {
                job = Take(worker, (int)JobPriority.Normal, fair);
                if (job is not null)
                {
                    worker.PassedOverLow++;
                }
                else if (!lowTurn)
                {
                    job = Take(worker, (int)JobPriority.Low, fair);
                    if (job is not null)
                    {
                        worker.PassedOverLow = 0;
                    }
                }
            }
        }

        if (job is null)
        {
            return false;
        }

        // Counts jobs, not looks into empty queues, so which pick is the fair one does not depend on idle spinning.
        worker.PickCount++;
        job.Execute();
        return true;
    }

    private bool TryHelpParallel()
    {
        if (Volatile.Read(ref _openBatches) == 0)
        {
            return false;
        }

        foreach (ParallelBatch batch in _batches)
        {
            if (batch.TryJoin())
            {
                batch.Help();
                return true;
            }
        }

        return false;
    }

    /// <summary>Removes entries until it can claim one. Entries of jobs that a waiter has claimed are discarded.</summary>
    private JobHandle? Take(Worker worker, int priority, bool fair)
    {
        while (true)
        {
            JobHandle? job = TakeEntry(worker, priority, fair);
            if (job is null || job.TryClaim())
            {
                return job;
            }
        }
    }

    private JobHandle? TakeEntry(Worker worker, int priority, bool fair)
    {
        WorkDeque own = worker.Deques[priority];
        JobHandle? job;
        if (fair)
        {
            // The two sources take turns, because either one could be busy for good.
            bool ownFirst = (worker.PickCount / OldestFirstInterval & 1) == 0;
            if (ownFirst && TakeOldest(own) is JobHandle oldest)
            {
                return oldest;
            }

            if (_shared[priority].TryDequeue(out job))
            {
                return job;
            }

            if (!ownFirst && TakeOldest(own) is JobHandle other)
            {
                return other;
            }
        }

        job = own.Pop() as JobHandle;
        if (job is not null)
        {
            return job;
        }

        return _shared[priority].TryDequeue(out job) ? job : StealFor(worker, priority);
    }

    /// <summary>The owner takes from the thieves' end of its deque.</summary>
    private static JobHandle? TakeOldest(WorkDeque deque)
    {
        while (deque.Count > 0)
        {
            if (deque.Steal(out bool contended) is JobHandle job)
            {
                return job;
            }

            if (!contended)
            {
                break;
            }
        }

        return null;
    }

    private JobHandle? StealFor(Worker? thief, int priority)
    {
        int count = _workers.Length;
        int first = thief is null ? 0 : ++thief.Victim;
        for (int i = 0; i < count; i++)
        {
            Worker victim = _workers[(int)((uint)(first + i) % (uint)count)];
            if (victim == thief)
            {
                continue;
            }

            WorkDeque deque = victim.Deques[priority];
            bool contended;
            do
            {
                if (deque.Count == 0)
                {
                    break;
                }

                if (deque.Steal(out contended) is JobHandle job)
                {
                    if (thief is not null)
                    {
                        Volatile.Write(ref thief.Steals, thief.Steals + 1);
                    }

                    return job;
                }
            }
            while (contended);
        }

        return null;
    }

    /// <summary>True if there is work that any worker of the pool may take.</summary>
    private bool HasSharedWork()
    {
        for (int priority = 0; priority < PriorityCount; priority++)
        {
            if (!_shared[priority].IsEmpty)
            {
                return true;
            }
        }

        foreach (Worker worker in _workers)
        {
            if (worker.HasLocalWork())
            {
                return true;
            }
        }

        if (Volatile.Read(ref _openBatches) != 0)
        {
            foreach (ParallelBatch batch in _batches)
            {
                if (batch.CanJoin)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void Park(Worker worker)
    {
        // Two full fences, then the re-check: whoever publishes work or stops the pool after this point sees the worker as
        // parked, and anything published before it is seen by the check. The count goes up first so that it never reads lower
        // than the number of parked workers. The tests do not reliably catch a missing fence or re-check (the loss needs a push
        // in a window of a few instructions, and the next push hides it), so keep this order and the one in Schedule.
        Interlocked.Increment(ref _parkedCount);
        Interlocked.Exchange(ref worker.Parked, Worker.Asleep);

        if ((_stopping || HasSharedWork()) && TryUnpark(worker))
        {
            return;
        }

        // Either nothing to do, or a waker has already claimed this worker and its permit is on the way.
        worker.Signal.Wait();
    }

    private bool TryUnpark(Worker worker)
    {
        if (Volatile.Read(ref worker.Parked) != Worker.Asleep
            || Interlocked.CompareExchange(ref worker.Parked, Worker.Awake, Worker.Asleep) != Worker.Asleep)
        {
            return false;
        }

        Interlocked.Decrement(ref _parkedCount);
        return true;
    }

    /// <summary>Wakes up to <paramref name="count"/> sleeping workers. The caller has published the work with a full fence.</summary>
    private void WakeForWork(int count)
    {
        if (Volatile.Read(ref _parkedCount) == 0)
        {
            return;
        }

        foreach (Worker worker in _workers)
        {
            if (TryUnpark(worker))
            {
                worker.Signal.Release();
                if (--count == 0)
                {
                    return;
                }
            }
        }
    }
}
