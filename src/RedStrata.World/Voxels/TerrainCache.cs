using System;
using System.Collections.Concurrent;
using System.Threading;
using RedStrata.Core.Collections;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// Materialises natural terrain per chunk column on <see cref="JobScheduler"/> workers so cell reads need not
/// re-run the generator.
/// Thread safety: every member is owner-thread only (the sim thread that owns the <see cref="VoxelWorld"/>),
/// except the internal worker job, which only reads the stateless field and pushes a result to a concurrent queue.
/// Workers never touch the entry map; <see cref="Pump"/> integrates finished columns on the owner thread.
/// </summary>
public sealed class TerrainCache : IDisposable
{
    private sealed class Job
    {
        public readonly TerrainCache Cache;
        public readonly int Cx;
        public readonly int Cz;
        public readonly int Ticket;
        public TerrainColumn? Result;

        /// <summary>Set by the owner thread (Release); the worker skips generation when it sees it.</summary>
        public volatile bool Cancelled;

        /// <summary>Set by the worker when generation threw.</summary>
        public bool Failed;

        public Job(TerrainCache cache, int cx, int cz, int ticket)
        {
            Cache = cache;
            Cx = cx;
            Cz = cz;
            Ticket = ticket;
        }
    }

    private struct Entry
    {
        public int Ticket;
        public TerrainColumn? Column;
        public Job? Job;          // queued or running job; null once consumed
        public int RetryAtPump;   // after a failure: first Pump count at which Request may re-queue
    }

    /// <summary>Pump calls a failed column waits before <see cref="Request"/> re-queues it.</summary>
    public const int FailureBackoffPumps = 60;

    private static readonly Action<object?> RunJob = static state =>
    {
        var job = (Job)state!;
        TerrainCache cache = job.Cache;
        try
        {
            if (!cache._disposed && !job.Cancelled)
            {
                job.Result = TerrainColumn.Generate(cache._field, cache._layout, cache._materials, job.Cx, job.Cz);
            }
        }
        catch (Exception)
        {
            job.Failed = true;
            Interlocked.Increment(ref cache._failures);
        }

        cache._finished.Enqueue(job);
    };

    private readonly IBaseField _field;
    private readonly WorldLayout _layout;
    private readonly MaterialRegistry? _materials;
    private readonly JobScheduler _jobs;
    private readonly int _maxColumns;
    private readonly LongMap<Entry> _entries = new();
    private readonly ConcurrentQueue<Job> _finished = new();
    private int _nextTicket;
    private int _readyCount;
    private int _inFlight;
    private int _failures;
    private int _pendingCancelled;
    private int _pumpCount;
    private volatile bool _disposed;

    /// <summary>Creates a cache holding at most <paramref name="maxColumns"/> requested or ready columns.</summary>
    /// <param name="field">Generator.</param>
    /// <param name="layout">Vertical layout.</param>
    /// <param name="jobs">Workers.</param>
    /// <param name="maxColumns">Capacity.</param>
    /// <param name="materials">Tells which land is <see cref="MaterialFlags.Layered"/>; without it every cell is full.</param>
    public TerrainCache(IBaseField field, WorldLayout layout, JobScheduler jobs, int maxColumns, MaterialRegistry? materials = null)
    {
        _field = field ?? throw new ArgumentNullException(nameof(field));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        if (maxColumns < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxColumns));
        }

        _layout = layout;
        _materials = materials;
        _maxColumns = maxColumns;
    }

    /// <summary>Columns integrated and readable.</summary>
    public int ReadyCount => _readyCount;

    /// <summary>Columns requested but not yet integrated.</summary>
    public int InFlight => _inFlight;

    /// <summary>Number of generation jobs that threw. The affected entries are reset so a later request retries.</summary>
    public int Failures => Volatile.Read(ref _failures);

    /// <summary>Released columns whose job is still queued or running (they still occupy capacity until Pump drains them).</summary>
    public int PendingCancelled => _pendingCancelled;

    /// <summary>
    /// Maximum number of requested plus ready columns plus released-but-still-queued jobs. Cancelled jobs are skipped
    /// by workers without generating, and stop counting once <see cref="Pump"/> consumes them.
    /// </summary>
    public int Capacity => _maxColumns;

    /// <summary>
    /// Queues generation of a column. No-op (true) when already requested or ready; false when disposed or when
    /// entries + released-but-unconsumed jobs reach <see cref="Capacity"/>. A column whose generation threw stays
    /// requested but is re-queued only by a Request made at least <see cref="FailureBackoffPumps"/> Pump calls after the failure.
    /// </summary>
    public bool Request(int cx, int cz)
    {
        if (_disposed)
        {
            return false;
        }

        long key = MathX.Pack(cx, cz);
        ref Entry existing = ref _entries.GetValueRefOrNullRef(key);
        if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref existing))
        {
            if (existing.Column == null && existing.Job == null && _pumpCount >= existing.RetryAtPump)
            {
                int retryTicket = ++_nextTicket;
                var retryJob = new Job(this, cx, cz, retryTicket);
                existing.Ticket = retryTicket;
                existing.Job = retryJob;
                _jobs.Schedule(RunJob, retryJob);
            }

            return true;
        }

        if (_entries.Count + _pendingCancelled >= _maxColumns)
        {
            return false;
        }

        int ticket = ++_nextTicket;
        var job = new Job(this, cx, cz, ticket);
        _entries[key] = new Entry { Ticket = ticket, Job = job };
        _inFlight++;
        _jobs.Schedule(RunJob, job);
        return true;
    }

    /// <summary>
    /// Forgets a column. A queued job is cancelled: workers skip it without generating, and it counts toward
    /// capacity until <see cref="Pump"/> consumes it.
    /// </summary>
    public void Release(int cx, int cz)
    {
        long key = MathX.Pack(cx, cz);
        if (!_entries.TryGetValue(key, out Entry entry))
        {
            return;
        }

        _entries.Remove(key);
        if (entry.Column != null)
        {
            _readyCount--;
        }
        else
        {
            _inFlight--;
            if (entry.Job != null)
            {
                entry.Job.Cancelled = true;
                _pendingCancelled++;
            }
        }
    }

    /// <summary>True when the column is integrated and readable.</summary>
    public bool IsReady(int cx, int cz) =>
        _entries.TryGetValue(MathX.Pack(cx, cz), out Entry entry) && entry.Column != null;

    /// <summary>True when the column and its 8 neighbours are ready.</summary>
    public bool IsAreaReady(int cx, int cz)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!IsReady(cx + dx, cz + dz))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Integrates up to <paramref name="max"/> finished jobs. Returns how many results were consumed.</summary>
    public int Pump(int max = int.MaxValue)
    {
        _pumpCount++;
        int consumed = 0;
        while (consumed < max && _finished.TryDequeue(out Job? job))
        {
            consumed++;
            if (job.Cancelled)
            {
                _pendingCancelled--;
                continue;
            }

            if (_disposed)
            {
                continue;
            }

            long key = MathX.Pack(job.Cx, job.Cz);
            ref Entry entry = ref _entries.GetValueRefOrNullRef(key);
            if (System.Runtime.CompilerServices.Unsafe.IsNullRef(ref entry) || entry.Ticket != job.Ticket || entry.Column != null)
            {
                continue; // released (or released and re-requested) while in flight
            }

            entry.Job = null;
            if (job.Failed)
            {
                entry.RetryAtPump = _pumpCount + FailureBackoffPumps; // stays requested; retried after backoff
                continue;
            }

            if (job.Result == null)
            {
                _entries.Remove(key);
                _inFlight--;
                continue;
            }

            entry.Column = job.Result;
            _inFlight--;
            _readyCount++;
        }

        return consumed;
    }

    /// <summary>Looks up a ready column.</summary>
    public bool TryGetColumn(int cx, int cz, out TerrainColumn? column)
    {
        if (_entries.TryGetValue(MathX.Pack(cx, cz), out Entry entry) && entry.Column != null)
        {
            column = entry.Column;
            return true;
        }

        column = null;
        return false;
    }

    /// <summary>Stops accepting work. In-flight jobs may finish; their results are dropped.</summary>
    public void Dispose()
    {
        _disposed = true;
    }
}
