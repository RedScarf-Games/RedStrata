using System;
using RedStrata.World;

namespace RedStrata.Simulation;

/// <summary>
/// A unit of simulation logic. Systems declare what they read and write so the scheduler can order
/// them and, when parallel execution is enabled, run non-conflicting systems together.
/// </summary>
public interface ISystem
{
    /// <summary>Unique name. Used in Before/After references and metric names.</summary>
    string Name { get; }

    /// <summary>Phase this system runs in.</summary>
    SimPhase Phase { get; }

    /// <summary>How often the system runs.</summary>
    Cadence Cadence => Cadence.EveryTick;

    /// <summary>Component, resource, or event types this system reads.</summary>
    Type[] Reads => Array.Empty<Type>();

    /// <summary>Component, resource, or event types this system writes.</summary>
    Type[] Writes => Array.Empty<Type>();

    /// <summary>Names of systems in the same phase that must run after this one.</summary>
    string[] Before => Array.Empty<string>();

    /// <summary>Names of systems in the same phase that must run before this one.</summary>
    string[] After => Array.Empty<string>();

    /// <summary>When true, the system is skipped on ticks with no active regions.</summary>
    bool RegionScoped => false;

    /// <summary>Per-tick time budget in milliseconds. Zero or less disables overrun counting.</summary>
    double BudgetMs => 0;

    /// <summary>Runs the system for one tick.</summary>
    void Run(in TickContext ctx);
}
