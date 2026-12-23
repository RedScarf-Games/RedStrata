using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace RedStrata.Core.Jobs;

/// <summary>Completion handle for a scheduled job. It is also the queued work item, so scheduling allocates only this object.</summary>
public sealed class JobHandle
{
    private ManualResetEventSlim? _event;
    private Action<object?>? _work;
    private object? _state;
    private Exception? _error;

    /// <summary>
    /// Zero while queued, then the managed id of the thread that runs the job. Set once by a compare-exchange, so a job has one
    /// runner however many queues and waiters see it.
    /// </summary>
    private int _runner;
    private int _completed;

    internal JobHandle(Action<object?> work, object? state)
    {
        _work = work;
        _state = state;
    }

    private JobHandle() => _completed = 1;

    public bool IsCompleted => Volatile.Read(ref _completed) != 0;

    /// <summary>The exception thrown by the job, or null. Meaningful once <see cref="IsCompleted"/> is true.</summary>
    public Exception? Error => _error;

    /// <summary>True once some thread has taken the job; a queue entry for it is then stale.</summary>
    internal bool IsClaimed => Volatile.Read(ref _runner) != 0;

    /// <summary>
    /// Blocks until the job has finished and rethrows its failure as an <see cref="AggregateException"/>.
    /// <para>
    /// On a worker thread of any <see cref="JobScheduler"/>, and inside a job or <see cref="JobScheduler.ParallelFor"/> body that
    /// the calling thread runs itself (also through <see cref="JobScheduler.TryRunOne"/>), a job
    /// that no thread has started yet runs right here, on the calling thread and on top of its stack, whichever scheduler it
    /// was scheduled on. Otherwise the thread blocks. No other job is ever run, so Wait is re-entrant only for the waited job and
    /// what that job waits for, and a job may wait for any job that does not wait for it in turn. Still do not wait while
    /// holding a lock the job takes (on the same thread the lock would be entered again) or while thread-affine state that the
    /// job touches is half updated.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The job is running on the calling thread: it waits for itself, directly or through jobs it ran inside a wait.
    /// </exception>
    /// <exception cref="InsufficientExecutionStackException">
    /// The chain of jobs that wait for each other on this thread is too deep to run one more here. The job stays queued.
    /// </exception>
    public void Wait()
    {
        if (!IsCompleted)
        {
            Block(Timeout.InfiniteTimeSpan);
        }

        if (_error is not null)
        {
            throw new AggregateException("Job failed.", _error);
        }
    }

    /// <summary>
    /// Waits at most <paramref name="timeout"/> and returns whether the job finished; job failures are not thrown.
    /// A timed wait only blocks and never runs the job itself, because the job may depend on what the caller does after the
    /// timeout: waiting inside a job for one that no worker is free to start returns false. A zero timeout only polls.
    /// <see cref="Timeout.InfiniteTimeSpan"/> behaves like <see cref="Wait()"/> in what it runs and throws for a self-wait.
    /// </summary>
    public bool Wait(TimeSpan timeout)
    {
        long milliseconds = (long)timeout.TotalMilliseconds;
        if (milliseconds < -1 || milliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        if (IsCompleted)
        {
            return true;
        }

        return milliseconds != 0 && Block(timeout);
    }

    public static JobHandle Completed() => new();

    /// <summary>Makes the calling thread the runner. It must call <see cref="Execute"/> if this returns true.</summary>
    internal bool TryClaim() => Interlocked.CompareExchange(ref _runner, Environment.CurrentManagedThreadId, 0) == 0;

    /// <summary>Runs the job. Called exactly once, by the thread whose <see cref="TryClaim"/> succeeded.</summary>
    internal void Execute()
    {
        try
        {
            _work!(_state);
        }
        catch (Exception exception)
        {
            _error = exception;
        }

        // Stale queue entries, deque slots and callers can keep the handle; do not keep the job's state alive through it.
        _work = null;
        _state = null;

        // Full fence: publishes _error and the job's writes, and orders the completion before the read of the event. A waiter
        // publishes the event first and checks completion second, so one of the two sides sees the other. No test can force the
        // interleaving that breaks without this order (it would show as a rare lost wake-up), so keep both fences.
        Interlocked.Exchange(ref _completed, 1);
        Volatile.Read(ref _event)?.Set();
    }

    private bool Block(TimeSpan timeout)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            int runner = Volatile.Read(ref _runner);
            if (runner == Environment.CurrentManagedThreadId)
            {
                // The job is below this call on the same stack and cannot finish while the call blocks.
                throw new InvalidOperationException("The job waits for itself, directly or through jobs it is waiting for.");
            }

            if (runner == 0 && JobScheduler.MayRunWhileWaiting && TryRunHere())
            {
                return true;
            }
        }

        ManualResetEventSlim? done = Volatile.Read(ref _event);
        if (done is null)
        {
            var created = new ManualResetEventSlim(false);
            done = Interlocked.CompareExchange(ref _event, created, null) ?? created;
        }

        // Orders the publication of the event before the completion check (pairs with the exchange in Execute).
        // No test fails without this fence: the race window is too narrow to force. Do not remove it because a run is green.
        Interlocked.MemoryBarrier();
        return IsCompleted || done.Wait(timeout);
    }

    private bool TryRunHere()
    {
        // A very long chain of waits fails the waiting job instead of overflowing the stack and killing the process.
        RuntimeHelpers.EnsureSufficientExecutionStack();
        if (!TryClaim())
        {
            return false;
        }

        // Before the job runs, so that its own jobs do not bury the stale entry.
        JobScheduler.DropClaimedEntries();
        Execute();
        return true;
    }
}
