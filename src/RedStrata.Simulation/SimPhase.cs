namespace RedStrata.Simulation;

/// <summary>
/// Ordered phases of one simulation tick. Phases run strictly in this order; systems within a phase
/// run in dependency order, then registration order. Intents are drained at the start of <see cref="Input"/>.
/// </summary>
public enum SimPhase
{
    /// <summary>Input and intent consumption.</summary>
    Input = 0,

    /// <summary>Pre-simulation bookkeeping.</summary>
    PreSim = 1,

    /// <summary>Entity movement and physics integration.</summary>
    Movement = 2,

    /// <summary>World (voxel and region) updates.</summary>
    World = 3,

    /// <summary>Gameplay logic.</summary>
    Gameplay = 4,

    /// <summary>Post-simulation reconciliation.</summary>
    PostSim = 5,

    /// <summary>State capture and publication.</summary>
    Capture = 6,
}

/// <summary>Phase helpers.</summary>
public static class SimPhases
{
    /// <summary>Number of phases.</summary>
    public const int Count = 7;
}
