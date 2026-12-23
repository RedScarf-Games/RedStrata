using System;
using System.Threading;

namespace RedStrata.Core.Jobs;

/// <summary>
/// One reusable <see cref="JobScheduler.ParallelFor"/> slot. Helpers are never queued: idle workers find open slots and join
/// them, so the caller only ever waits for helpers that are already running, and reuse allocates nothing.
/// </summary>
internal sealed class ParallelBatch
{
    private const int OpenBit = int.MinValue;
    private const int MaxHelperShift = 16;
    private const int CountMask = 0xFFFF;

    private readonly ManualResetEventSlim _lastHelperLeft = new(false);
    private ParallelBody? _body;
    private long _next;
    private int _count;
    private int _inUse;

    /// <summary>Open bit, helper limit and number of joined helpers in one word, so joining is a single compare-exchange.</summary>
    private int _state;
    private Exception? _error;

    public bool TryAcquire() => Volatile.Read(ref _inUse) == 0 && Interlocked.CompareExchange(ref _inUse, 1, 0) == 0;

    /// <summary>Sets up the acquired slot and publishes it to helpers.</summary>
    public void Open(ParallelBody body, int count, int helpers)
    {
        _body = body;
        _count = count;
        _error = null;
        _next = 0;
        _lastHelperLeft.Reset();

        // Full fence: the fields above are visible to whoever sees the open state, and the open state is visible before the
        // caller looks for parked workers.
        Interlocked.Exchange(ref _state, OpenBit | (Math.Min(helpers, 0x7FFF) << MaxHelperShift));
    }

    /// <summary>True while a helper could still join and find an unclaimed index.</summary>
    public bool CanJoin
    {
        get
        {
            int state = Volatile.Read(ref _state);
            return state < 0
                && (state & CountMask) < ((state & ~OpenBit) >> MaxHelperShift)
                && Volatile.Read(ref _next) < Volatile.Read(ref _count);
        }
    }

    public bool TryJoin()
    {
        while (CanJoin)
        {
            int state = Volatile.Read(ref _state);
            if (state >= 0 || (state & CountMask) >= ((state & ~OpenBit) >> MaxHelperShift))
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _state, state + 1, state) == state)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Body of a joined helper.</summary>
    public void Help()
    {
        Run();

        // After the decrement the slot may be reused, unless the owner is waiting for exactly this signal. Never signal while
        // the slot is open: the event would stay set and Close could return with a late joiner still inside. The window is a
        // narrow race that the unit tests do not catch; only long stress runs have shown it.
        if ((Interlocked.Decrement(ref _state) & (OpenBit | CountMask)) == 0)
        {
            _lastHelperLeft.Set();
        }
    }

    public void Run()
    {
        ParallelBody body = _body!;
        int count = _count;
        while (Volatile.Read(ref _error) is null)
        {
            long index = Interlocked.Increment(ref _next) - 1;
            if (index >= count)
            {
                return;
            }

            try
            {
                body((int)index);
            }
            catch (Exception exception)
            {
                Interlocked.CompareExchange(ref _error, exception, null);
            }
        }
    }

    /// <summary>Stops new joins, waits for the joined helpers, releases the slot and returns the first failure.</summary>
    public Exception? Close()
    {
        if ((Interlocked.And(ref _state, ~OpenBit) & CountMask) != 0)
        {
            _lastHelperLeft.Wait();
        }

        Exception? error = _error;
        _error = null;
        _body = null;
        Volatile.Write(ref _inUse, 0);
        return error;
    }
}
