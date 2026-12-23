using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.World.Voxels;

namespace RedStrata.Simulation;

/// <summary>
/// Owns one simulation world: entities, optional voxels, events, intents, transactions and the system scheduler.
/// Each host is independent, so several may run in one process.
/// </summary>
public sealed class SimulationHost : IDisposable
{
    private readonly SimulationOptions _options;
    private readonly SimServices _svc;
    private readonly JobScheduler? _jobs;
    private bool _disposed;

    /// <summary>Creates a host. Throws if <paramref name="options"/> is invalid.</summary>
    public SimulationHost(SimulationOptions options, VoxelWorld? voxels = null, MetricsRegistry? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        Metrics = metrics ?? new MetricsRegistry();
        Clock = new SimClock(options.TickRate, options.MaxCatchUp);
        Events = new EventBus();
        Intents = new IntentHub(Events);
        Transactions = new TransactionCoordinator();
        Entities = new EntityWorld();
        Voxels = voxels;
        _jobs = options.Parallel ? new JobScheduler(options.WorkerCount, "rs-sim") : null;
        Scheduler = new SystemScheduler(Metrics, _jobs);
        _svc = new SimServices
        {
            Entities = Entities,
            Voxels = voxels,
            Events = Events,
            Transactions = Transactions,
            Intents = Intents,
            Seed = options.Seed,
            Dt = Clock.TickSeconds,
        };
    }

    /// <summary>Entity world of this host.</summary>
    public EntityWorld Entities { get; }
    /// <summary>Optional voxel world.</summary>
    public VoxelWorld? Voxels { get; }
    /// <summary>Events published during ticks.</summary>
    public EventBus Events { get; }
    /// <summary>Intent queue; submit from any thread.</summary>
    public IntentHub Intents { get; }
    /// <summary>Pending world transactions, committed at the commit point of each tick.</summary>
    public TransactionCoordinator Transactions { get; }
    /// <summary>Fixed-rate clock.</summary>
    public SimClock Clock { get; }
    /// <summary>Metrics sink for system timing.</summary>
    public MetricsRegistry Metrics { get; }
    /// <summary>System scheduler; register systems here before the first step.</summary>
    public SystemScheduler Scheduler { get; }

    /// <summary>Advances exactly one tick, running all phases in order.</summary>
    public void Step()
    {
        ThrowIfDisposed();
        if (!Scheduler.IsBuilt) Scheduler.Build();

        ulong tick = Clock.TickNumber;
        _svc.Tick = tick;
        _svc.Seed = Hash64.Mix(_options.Seed, (long)tick);

        Intents.Drain(tick);
        for (int p = (int)SimPhase.Input; p <= (int)SimPhase.PostSim; p++)
        {
            Scheduler.RunPhase((SimPhase)p, _svc);
            if (p == (int)SimPhase.PostSim)
                Transactions.CommitAll(Entities, Voxels, Events, tick);
        }
        Scheduler.RunPhase(SimPhase.Capture, _svc);

        Events.AdvanceTick();
        Clock.CompleteTick();
        Entities.AdvanceVersion();
    }

    /// <summary>Converts elapsed wall time into whole ticks (capped by MaxCatchUp) and steps them. Returns ticks run.</summary>
    public int Advance(double elapsedSeconds)
    {
        ThrowIfDisposed();
        int ticks = Clock.Accumulate(elapsedSeconds);
        for (int i = 0; i < ticks; i++) Step();
        return ticks;
    }

    /// <summary>Steps <paramref name="ticks"/> ticks regardless of the clock.</summary>
    public void RunFor(int ticks)
    {
        ThrowIfDisposed();
        if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks), "Tick count must not be negative.");
        for (int i = 0; i < ticks; i++) Step();
    }

    /// <summary>Pauses <see cref="Advance"/>; explicit steps still run.</summary>
    public void Pause() => Clock.Paused = true;

    /// <summary>Resumes <see cref="Advance"/>.</summary>
    public void Resume() => Clock.Paused = false;

    /// <summary>Runs exactly one tick while paused or running.</summary>
    public void SingleStep() => Step();

    /// <summary>Replaces the active region set used by region-scoped systems.</summary>
    public void SetActiveRegions(ReadOnlySpan<RegionPos> regions)
    {
        ThrowIfDisposed();
        if (_svc.ActiveRegions.Length < regions.Length)
            _svc.ActiveRegions = new RegionPos[regions.Length];
        regions.CopyTo(_svc.ActiveRegions);
        _svc.ActiveCount = regions.Length;
    }

    /// <summary>Fills <paramref name="list"/> with per-system statistics.</summary>
    public void DescribeSystems(List<SystemInfo> list) => Scheduler.Describe(list);

    /// <summary>
    /// Hash of the simulation state: tick number, full entity state (see
    /// <see cref="EntityWorld.ComputeStateHash"/>) and the voxel change stamp.
    /// </summary>
    public ulong StateHash()
    {
        ulong h = Hash64.Mix(_options.Seed, (long)Clock.TickNumber);
        h = Hash64.Mix(h, (long)Entities.ComputeStateHash(_options.Seed));
        if (Voxels is not null) h = Hash64.Mix(h, (long)Voxels.CurrentStamp);
        return h;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _jobs?.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SimulationHost));
    }
}
