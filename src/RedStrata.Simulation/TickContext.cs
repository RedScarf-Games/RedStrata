using System;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Simulation;

/// <summary>
/// Shared per-tick state the host hands to the simulation. Owned by SimulationHost;
/// this class is internal so the public surface stays on <see cref="TickContext"/>.
/// </summary>
internal sealed class SimServices
{
    public EntityWorld Entities = null!;
    public VoxelWorld? Voxels;
    public EventBus Events = null!;
    public TransactionCoordinator Transactions = null!;
    public IntentHub Intents = null!;
    public ulong Tick;
    public ulong Seed;
    public double Dt;
    public RegionPos[] ActiveRegions = new RegionPos[16];
    public int ActiveCount;
}

/// <summary>
/// Context passed to <see cref="ISystem.Run"/>. Valid only for the duration of the call.
/// </summary>
public readonly ref struct TickContext
{
    /// <summary>Tick being simulated (0-based).</summary>
    public readonly ulong Tick;

    /// <summary>Deterministic seed for this tick: <c>Hash64.Mix(worldSeed, tick)</c>.</summary>
    public readonly ulong TickSeed;

    /// <summary>Fixed step length in seconds.</summary>
    public readonly double Dt;

    /// <summary>Phase currently executing.</summary>
    public readonly SimPhase Phase;

    /// <summary>Entity world.</summary>
    public readonly EntityWorld Entities;

    /// <summary>Voxel world, or null when the host has none.</summary>
    public readonly VoxelWorld? Voxels;

    /// <summary>Event bus. Read previous-tick and current-tick events.</summary>
    public readonly EventBus Events;

    /// <summary>Transaction factory. Create with SimulationHost.BeginTransaction.</summary>
    public readonly TransactionCoordinator Transactions;

    /// <summary>Intent hub. Read accepted intents with <see cref="IntentHub.Accepted{T}"/>.</summary>
    public readonly IntentHub Intents;

    /// <summary>Command buffer owned by this system for the current batch; played back at batch end.</summary>
    public readonly CommandBuffer Commands;

    /// <summary>Regions active this tick, from SimulationHost.UpdateRegions.</summary>
    public readonly ReadOnlySpan<RegionPos> ActiveRegions;

    internal TickContext(SimServices s, SimPhase phase, CommandBuffer commands)
    {
        Tick = s.Tick;
        TickSeed = s.Seed;
        Dt = s.Dt;
        Phase = phase;
        Entities = s.Entities;
        Voxels = s.Voxels;
        Events = s.Events;
        Transactions = s.Transactions;
        Intents = s.Intents;
        Commands = commands;
        ActiveRegions = s.ActiveRegions.AsSpan(0, s.ActiveCount);
    }
}
