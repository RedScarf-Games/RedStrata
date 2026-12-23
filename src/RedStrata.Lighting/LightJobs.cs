using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using RedStrata.Core.Jobs;

namespace RedStrata.Lighting;

/// <summary>
/// Solves columns on workers. The owner thread calls everything here. Nothing waits for the workers: to stop, cancel the slots
/// and forget this object.
/// </summary>
internal sealed class LightJobs
{
    /// <summary>All slots together stay below this many bytes, captured edits aside.</summary>
    private const long MaxBytes = 32L << 20;

    /// <summary>Slots that are created per pump. One has about 200 KB in a world that is 256 high.</summary>
    internal const int MaxNewSlots = 8;

    private static readonly Action<object?> RunJob = static state => ((LightSlot)state!).Run();

    private readonly JobScheduler _jobs;
    private readonly LightPropsResolver _props;
    private readonly int _sectionCount;
    private readonly List<LightSlot> _all = new();
    private readonly Stack<LightSlot> _free = new();
    private readonly ConcurrentQueue<LightSlot> _finished = new();
    private int _started;
    private int _newSlots = MaxNewSlots;

    public LightJobs(JobScheduler jobs, LightPropsResolver props, int sectionCount, int slots)
    {
        _jobs = jobs;
        _props = props;
        _sectionCount = sectionCount;
        Slots = (int)Math.Clamp(MaxBytes / ColumnSolver.MaxBytes(sectionCount), 1, slots);
    }

    /// <summary>Columns that can be solved at a time.</summary>
    public int Slots { get; }

    /// <summary>Slots that exist, for tests.</summary>
    public int Created => _all.Count;

    /// <summary>A slot is unused or may be created in this pump.</summary>
    public bool HasFree => _free.Count > 0 || (_newSlots > 0 && _all.Count < Slots);

    /// <summary>Jobs that wait or run, an estimate.</summary>
    public int Unfinished => _started - _finished.Count;

    /// <summary>Memory of the slots, captured edits aside, for measurements while no job runs.</summary>
    public long Bytes
    {
        get
        {
            long bytes = 0;
            foreach (LightSlot slot in _all)
            {
                bytes += slot.Solver.Bytes;
            }

            return bytes;
        }
    }

    /// <summary>Allows some more slots to be created.</summary>
    public void NextPump() => _newSlots = MaxNewSlots;

    /// <summary>Takes an unused slot; <see cref="HasFree"/> must be true.</summary>
    public LightSlot Rent()
    {
        if (!_free.TryPop(out LightSlot? slot))
        {
            slot = new LightSlot(_sectionCount, _props, _finished);
            _all.Add(slot);
            _newSlots--;
        }

        return slot;
    }

    /// <summary>Hands a slot with captured cells to a worker. It comes back through <see cref="TryTakeFinished"/>, cancelled or not.</summary>
    public void Start(LightSlot slot)
    {
        _jobs.Schedule(RunJob, slot);
        _started++;
    }

    /// <summary>Takes a slot that its job has finished with.</summary>
    public bool TryTakeFinished(out LightSlot? slot)
    {
        if (!_finished.TryDequeue(out slot))
        {
            return false;
        }

        _started--;
        return true;
    }

    /// <summary>Gives back a slot that no job has.</summary>
    public void Return(LightSlot slot)
    {
        slot.Clear();
        _free.Push(slot);
    }
}
