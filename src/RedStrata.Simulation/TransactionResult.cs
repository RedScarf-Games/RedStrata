namespace RedStrata.Simulation;

/// <summary>Final outcome of a submitted world transaction.</summary>
public enum TransactionOutcome : byte
{
    /// <summary>All voxel edits and entity commands were applied.</summary>
    Committed,
    /// <summary>A key it claimed was already claimed by an earlier committed transaction this tick.</summary>
    Conflict,
    /// <summary>A precondition evaluated false against the state at commit time. Nothing was applied.</summary>
    PreconditionFailed,
    /// <summary>Applying a voxel or entity change failed. Voxel edits were rolled back where possible.</summary>
    ApplyFailed,
}

/// <summary>Event published to the <see cref="EventBus"/> for each transaction decided at commit.</summary>
public readonly struct TransactionResult
{
    /// <summary>Creates a result.</summary>
    public TransactionResult(int sourceId, ulong sequence, ulong tick, TransactionOutcome outcome, string detail)
    {
        SourceId = sourceId;
        Sequence = sequence;
        Tick = tick;
        Outcome = outcome;
        Detail = detail;
    }

    /// <summary>Source id of the transaction.</summary>
    public int SourceId { get; }

    /// <summary>Per-source sequence of the transaction.</summary>
    public ulong Sequence { get; }

    /// <summary>Simulation tick at which the commit point ran.</summary>
    public ulong Tick { get; }

    /// <summary>Outcome.</summary>
    public TransactionOutcome Outcome { get; }

    /// <summary>Short constant description of the reason; empty when committed.</summary>
    public string Detail { get; }
}
