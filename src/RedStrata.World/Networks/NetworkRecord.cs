using System.Collections.Generic;

namespace RedStrata.World.Networks;

/// <summary>Internal per-network state: sorted member keys and per-kind capacity totals.</summary>
internal sealed class NetworkRecord
{
    public NetworkRecord(long id, int capacityHint)
    {
        Id = id;
        Keys = new List<long>(capacityHint);
    }

    /// <summary>Lowest member key; the network id.</summary>
    public long Id;

    /// <summary>Member keys in ascending order.</summary>
    public readonly List<long> Keys;

    /// <summary>Summed node capacity per kind.</summary>
    public readonly long[] Capacity = new long[NetworkCells.KindCount];
}

/// <summary>Internal per-node state.</summary>
internal struct NodeRecord
{
    public byte Kind;
    public byte Mask;
    public long Capacity;
    public NetworkRecord Net;
}
