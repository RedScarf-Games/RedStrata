using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using RedStrata.Core.Mathematics;

namespace RedStrata.Storage;

/// <summary>Handle for a queued region load. Used to cancel the request.</summary>
public readonly record struct RegionTicket(long Value);

/// <summary>A finished region load, delivered to the simulation thread through <see cref="RegionStreamer.DrainCompleted"/>.</summary>
public readonly record struct RegionStreamResult(RegionPos Pos, RegionTicket Ticket, RegionLoadStatus Status, byte[]? Payload);

/// <summary>
/// Loads regions on background IO threads. Pending requests are served nearest-first to
/// <see cref="Focus"/>. Requests are bounded and cancellable; results are collected by the
/// simulation thread through <see cref="DrainCompleted"/>.
/// </summary>
public sealed class RegionStreamer : IDisposable
{
    private readonly WorldDirectory _world;
    private readonly object _gate = new();
    private readonly int _maxOutstanding;
    private readonly Thread[] _threads;

    // All guarded by _gate.
    private readonly Dictionary<long, Request> _byTicket = new();
    private readonly List<Request> _completed = new();
    private PriorityQueue<Request, long> _queue = new();
    private RegionPos _focus;
    private long _nextTicket;
    private long _nextSeq;
    private bool _hold;
    private bool _disposed;

    /// <summary>Creates a streamer with <paramref name="ioThreads"/> background readers.</summary>
    /// <param name="world">World to read from.</param>
    /// <param name="ioThreads">Number of IO threads (1 to 16).</param>
    /// <param name="maxOutstanding">Maximum requests that are queued, loading, or awaiting drain.</param>
    public RegionStreamer(WorldDirectory world, int ioThreads = 2, int maxOutstanding = 256)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfLessThan(ioThreads, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ioThreads, 16);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutstanding, 1);

        _world = world;
        _maxOutstanding = maxOutstanding;
        _threads = new Thread[ioThreads];
        for (int i = 0; i < ioThreads; i++)
        {
            _threads[i] = new Thread(WorkerLoop) { IsBackground = true, Name = "RedStrata.RegionIO." + i };
            _threads[i].Start();
        }
    }

    /// <summary>Position that pending requests are prioritised around. Changing it re-sorts the queue.</summary>
    public RegionPos Focus
    {
        get { lock (_gate) { return _focus; } }
        set
        {
            lock (_gate)
            {
                if (_focus == value)
                {
                    return;
                }

                _focus = value;
                var queue = new PriorityQueue<Request, long>();
                foreach (Request req in _byTicket.Values)
                {
                    if (!req.InProgress)
                    {
                        queue.Enqueue(req, Priority(req.Pos, _focus, req.Seq));
                    }
                }

                _queue = queue;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Number of requests queued, loading, or awaiting drain.</summary>
    public int Outstanding
    {
        get { lock (_gate) { return _byTicket.Count; } }
    }

    /// <summary>Queues a load. Returns false when <c>maxOutstanding</c> is reached.</summary>
    public bool TryRequest(RegionPos pos, out RegionTicket ticket)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_byTicket.Count >= _maxOutstanding)
            {
                ticket = default;
                return false;
            }

            long seq = _nextSeq++;
            var req = new Request(new RegionTicket(++_nextTicket), pos, seq);
            _byTicket[req.Ticket.Value] = req;
            _queue.Enqueue(req, Priority(pos, _focus, seq));
            ticket = req.Ticket;
            Monitor.PulseAll(_gate);
            return true;
        }
    }

    /// <summary>Cancels a request that has not been drained. Returns false if it is unknown or already drained.</summary>
    public bool Cancel(RegionTicket ticket)
    {
        lock (_gate)
        {
            if (!_byTicket.Remove(ticket.Value, out Request? req))
            {
                return false;
            }

            req.Cancelled = true;
            return true;
        }
    }

    /// <summary>Moves finished loads into <paramref name="into"/> and frees their outstanding slots.</summary>
    /// <returns>Number of results appended.</returns>
    public int DrainCompleted(List<RegionStreamResult> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        lock (_gate)
        {
            int count = 0;
            foreach (Request req in _completed)
            {
                if (req.Cancelled)
                {
                    continue;
                }

                _byTicket.Remove(req.Ticket.Value);
                into.Add(new RegionStreamResult(req.Pos, req.Ticket, req.Status, req.Payload));
                count++;
            }

            _completed.Clear();
            return count;
        }
    }

    /// <summary>Test hook: while held, workers do not start new loads.</summary>
    internal void Hold(bool hold)
    {
        lock (_gate)
        {
            _hold = hold;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Test hook: blocks until at least <paramref name="count"/> results are awaiting drain, or the timeout expires.</summary>
    internal bool WaitForCompleted(int count, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        lock (_gate)
        {
            while (_completed.Count < count)
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    return false;
                }

                Monitor.Wait(_gate, (int)remaining);
            }

            return true;
        }
    }

    /// <summary>Stops the workers after any in-progress load finishes.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _hold = false;
            Monitor.PulseAll(_gate);
        }

        foreach (Thread t in _threads)
        {
            t.Join();
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            Request? req;
            lock (_gate)
            {
                while (true)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (!_hold && TryDequeue(out req))
                    {
                        break;
                    }

                    Monitor.Wait(_gate);
                }

                req.InProgress = true;
            }

            RegionLoadStatus status = _world.TryReadRegion(req.Pos, out byte[]? payload);

            lock (_gate)
            {
                req.InProgress = false;
                if (req.Cancelled)
                {
                    continue;
                }

                req.Status = status;
                req.Payload = payload;
                _completed.Add(req);
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Dequeues the next live request. Caller holds _gate. Skips cancelled entries.</summary>
    private bool TryDequeue([MaybeNullWhen(false)] out Request req)
    {
        while (_queue.TryDequeue(out Request? candidate, out _))
        {
            if (!candidate.Cancelled && _byTicket.ContainsKey(candidate.Ticket.Value))
            {
                req = candidate;
                return true;
            }
        }

        req = null;
        return false;
    }

    private static long Priority(RegionPos pos, RegionPos focus, long seq)
    {
        long dx = Math.Abs((long)pos.X - focus.X);
        long dz = Math.Abs((long)pos.Z - focus.Z);
        long dist = Math.Min(Math.Max(dx, dz), int.MaxValue);
        return (dist << 32) | (uint)seq;
    }

    private sealed class Request(RegionTicket ticket, RegionPos pos, long seq)
    {
        public RegionTicket Ticket { get; } = ticket;

        public RegionPos Pos { get; } = pos;

        public long Seq { get; } = seq;

        public bool Cancelled { get; set; }

        public bool InProgress { get; set; }

        public RegionLoadStatus Status { get; set; }

        public byte[]? Payload { get; set; }
    }
}
