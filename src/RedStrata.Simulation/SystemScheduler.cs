using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Entities;

namespace RedStrata.Simulation;

/// <summary>
/// Orders systems within each phase (Before/After edges, registration-index tie-break), groups
/// non-conflicting systems into batches, and runs them per tick. Commands recorded by each system
/// are replayed after its batch in topological order, so parallel and serial runs produce the same state.
/// </summary>
public sealed class SystemScheduler
{
    private sealed class Entry
    {
        public Entry(ISystem system, int index, MetricsRegistry metrics)
        {
            System = system;
            Index = index;
            Name = system.Name;
            Commands = new CommandBuffer();
            Timing = metrics.Histogram("sim.system." + Name + ".ms");
            Overruns = metrics.Counter("sim.system." + Name + ".overruns");
        }

        public ISystem System { get; }
        public int Index { get; }
        public string Name { get; }
        public CommandBuffer Commands { get; }
        public Histogram Timing { get; }
        public Counter Overruns { get; }
        public List<Entry> Successors { get; } = new();
        public int Indegree;
        public int Pending;
        public bool Done;
        public long Runs;
        public double TotalMs;
        public double MaxMs;
    }

    private readonly MetricsRegistry _metrics;
    private readonly JobScheduler? _jobs;
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, Entry> _byName = new(StringComparer.Ordinal);
    private readonly Entry[][][] _batches = new Entry[SimPhases.Count][][];
    private readonly ParallelBody _runItem;
    private SimServices? _svc;
    private Entry[]? _curBatch;
    private SimPhase _curPhase;
    private bool _built;

    /// <summary>Creates a scheduler. Batches run in parallel only when <paramref name="jobs"/> is non-null.</summary>
    public SystemScheduler(MetricsRegistry metrics, JobScheduler? jobs = null)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        _metrics = metrics;
        _jobs = jobs;
        _runItem = RunBatchItem;
    }

    /// <summary>True when the current registrations have been ordered and batched.</summary>
    public bool IsBuilt => _built;

    /// <summary>Registers a system. Names must be unique and non-blank.</summary>
    public void Add(ISystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (string.IsNullOrWhiteSpace(system.Name)) throw new ArgumentException("System name must not be blank.", nameof(system));
        if (_byName.ContainsKey(system.Name))
            throw new InvalidOperationException($"Duplicate system name '{system.Name}'.");
        if ((uint)(int)system.Phase >= SimPhases.Count)
            throw new ArgumentException($"System '{system.Name}' has an invalid phase.", nameof(system));

        var entry = new Entry(system, _entries.Count, _metrics);
        _entries.Add(entry);
        _byName.Add(system.Name, entry);
        _built = false;
    }

    /// <summary>Orders and batches all registered systems. Throws on unknown names, cross-phase edges or cycles.</summary>
    public void Build()
    {
        foreach (Entry e in _entries)
        {
            e.Successors.Clear();
            e.Indegree = 0;
        }

        foreach (Entry e in _entries)
        {
            foreach (string n in e.System.Before)
            {
                Entry t = Resolve(e, n);
                e.Successors.Add(t);
            }
            foreach (string n in e.System.After)
            {
                Entry t = Resolve(e, n);
                t.Successors.Add(e);
            }
        }
        foreach (Entry e in _entries)
            foreach (Entry s in e.Successors)
                s.Indegree++;

        var order = new List<Entry>(_entries.Count);
        var batches = new List<Entry[]>();
        for (int p = 0; p < SimPhases.Count; p++)
        {
            order.Clear();
            batches.Clear();
            BuildPhase((SimPhase)p, order);
            BatchPhase(order, batches);
            _batches[p] = batches.ToArray();
        }

        _built = true;
    }

    /// <summary>Fills <paramref name="list"/> with per-system statistics in registration order.</summary>
    public void Describe(List<SystemInfo> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        list.Clear();
        foreach (Entry e in _entries)
        {
            double avg = e.Runs > 0 ? e.TotalMs / e.Runs : 0.0;
            list.Add(new SystemInfo(e.Name, e.System.Phase, e.System.Cadence, avg, e.MaxMs, e.Runs));
        }
    }

    /// <summary>Runs one phase of the current tick. Builds the schedule first if needed.</summary>
    internal void RunPhase(SimPhase phase, SimServices svc)
    {
        if (!_built) Build();
        Entry[][] batches = _batches[(int)phase];
        for (int b = 0; b < batches.Length; b++)
        {
            Entry[] batch = batches[b];
            if (_jobs is not null && batch.Length > 1)
            {
                _svc = svc;
                _curBatch = batch;
                _curPhase = phase;
                _jobs.ParallelFor(batch.Length, _runItem, 1);
                _svc = null;
                _curBatch = null;
            }
            else
            {
                for (int i = 0; i < batch.Length; i++) RunEntry(batch[i], phase, svc);
            }

            for (int i = 0; i < batch.Length; i++)
            {
                batch[i].Commands.Playback(svc.Entities);
                batch[i].Commands.Clear();
            }
        }
    }

    private void RunBatchItem(int index)
    {
        RunEntry(_curBatch![index], _curPhase, _svc!);
    }

    private void RunEntry(Entry e, SimPhase phase, SimServices svc)
    {
        ISystem system = e.System;
        if (!system.Cadence.Due(svc.Tick)) return;
        if (system.RegionScoped && svc.ActiveCount == 0) return;

        long start = Stopwatch.GetTimestamp();
        var ctx = new TickContext(svc, phase, e.Commands);
        system.Run(in ctx);
        double ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;

        e.Runs++;
        e.TotalMs += ms;
        if (ms > e.MaxMs) e.MaxMs = ms;
        e.Timing.Record(ms);
        if (system.BudgetMs > 0 && ms > system.BudgetMs) e.Overruns.Add();
    }

    private Entry Resolve(Entry from, string name)
    {
        if (!_byName.TryGetValue(name, out Entry? target))
            throw new InvalidOperationException($"System '{from.Name}' references unknown system '{name}'.");
        if (target.System.Phase != from.System.Phase)
            throw new InvalidOperationException($"System '{from.Name}' ({from.System.Phase}) orders against '{name}' in phase {target.System.Phase}; ordering is only valid within a phase.");
        return target;
    }

    private void BuildPhase(SimPhase phase, List<Entry> order)
    {
        int count = 0;
        foreach (Entry e in _entries)
        {
            if (e.System.Phase != phase) continue;
            count++;
            e.Pending = e.Indegree;
            e.Done = false;
        }

        while (order.Count < count)
        {
            Entry? next = null;
            foreach (Entry e in _entries)
            {
                if (e.System.Phase == phase && !e.Done && e.Pending == 0) { next = e; break; }
            }
            if (next is null)
            {
                var stuck = new List<string>();
                foreach (Entry e in _entries)
                    if (e.System.Phase == phase && !e.Done) stuck.Add(e.Name);
                throw new InvalidOperationException($"Ordering cycle in phase {phase} among: {string.Join(", ", stuck)}.");
            }
            next.Done = true;
            order.Add(next);
            foreach (Entry s in next.Successors) s.Pending--;
        }
    }

    private static void BatchPhase(List<Entry> order, List<Entry[]> batches)
    {
        var current = new List<Entry>();
        foreach (Entry e in order)
        {
            foreach (Entry c in current)
            {
                if (Conflicts(c.System, e.System))
                {
                    batches.Add(current.ToArray());
                    current.Clear();
                    break;
                }
            }
            current.Add(e);
        }
        if (current.Count > 0) batches.Add(current.ToArray());
    }

    private static bool Conflicts(ISystem a, ISystem b)
    {
        if (IsExclusive(a) || IsExclusive(b)) return true;
        return Intersects(a.Writes, b.Reads) || Intersects(a.Writes, b.Writes) || Intersects(b.Writes, a.Reads);
    }

    private static bool IsExclusive(ISystem s) => s.Reads.Length == 0 && s.Writes.Length == 0;

    private static bool Intersects(Type[] x, Type[] y)
    {
        foreach (Type tx in x)
            foreach (Type ty in y)
                if (tx == ty) return true;
        return false;
    }
}
