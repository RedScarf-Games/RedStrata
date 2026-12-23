namespace RedStrata.World.Networks;

/// <summary>Kinds of network topology change reported through <see cref="NetworkGraph.DrainChanges"/>.</summary>
public enum NetworkChangeKind : byte
{
    /// <summary>A new network appeared; <see cref="NetworkChange.Id"/> is its id.</summary>
    Created,

    /// <summary>A network lost its last node; <see cref="NetworkChange.Id"/> is the removed id.</summary>
    Removed,

    /// <summary>Networks were joined; <see cref="NetworkChange.Id"/> is the survivor, <see cref="NetworkChange.Other"/> an absorbed id.</summary>
    Merged,

    /// <summary>A network was cut; <see cref="NetworkChange.Id"/> is the original id, <see cref="NetworkChange.Other"/> one resulting part id.</summary>
    Split,

    /// <summary>A network kept its members but its id changed; <see cref="NetworkChange.Other"/> is the old id.</summary>
    Renamed,

    /// <summary>A network's membership or aggregates changed without a topology change.</summary>
    Updated,

    /// <summary>A merging add was refused because the result would exceed the node bound; nothing changed.</summary>
    Overflow,
}

/// <summary>One topology change record.</summary>
public readonly struct NetworkChange
{
    /// <summary>Creates a change record.</summary>
    public NetworkChange(NetworkChangeKind kind, long id, long other, int nodeCount)
    {
        Kind = kind;
        Id = id;
        Other = other;
        NodeCount = nodeCount;
    }

    /// <summary>Kind of change.</summary>
    public NetworkChangeKind Kind { get; }

    /// <summary>Primary network id involved.</summary>
    public long Id { get; }

    /// <summary>Secondary network id, or -1 when not applicable.</summary>
    public long Other { get; }

    /// <summary>Node count of the primary network after the change (or the attempted size for overflow).</summary>
    public int NodeCount { get; }
}
