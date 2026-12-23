namespace RedStrata.Simulation;

/// <summary>A snapshot of one registered system's scheduling and timing statistics.</summary>
/// <param name="Name">System name.</param>
/// <param name="Phase">Phase the system runs in.</param>
/// <param name="Cadence">How often the system runs.</param>
/// <param name="AvgMs">Average run time in milliseconds over all runs.</param>
/// <param name="MaxMs">Maximum observed run time in milliseconds.</param>
/// <param name="Runs">Number of times the system has run.</param>
public readonly record struct SystemInfo(
    string Name,
    SimPhase Phase,
    Cadence Cadence,
    double AvgMs,
    double MaxMs,
    long Runs);
