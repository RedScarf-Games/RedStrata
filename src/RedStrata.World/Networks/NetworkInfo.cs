namespace RedStrata.World.Networks;

/// <summary>Snapshot of one network's size and per-kind capacity totals.</summary>
public readonly struct NetworkInfo
{
    private readonly long[] _capacity;

    internal NetworkInfo(long id, int nodeCount, long[] capacity)
    {
        Id = id;
        NodeCount = nodeCount;
        _capacity = capacity;
    }

    /// <summary>Network id (lowest packed node key).</summary>
    public long Id { get; }

    /// <summary>Number of nodes in the network.</summary>
    public int NodeCount { get; }

    /// <summary>Sum of node capacity for <paramref name="kind"/> at snapshot time.</summary>
    public long CapacityOf(byte kind) => _capacity is null || kind >= _capacity.Length ? 0 : _capacity[kind];
}
