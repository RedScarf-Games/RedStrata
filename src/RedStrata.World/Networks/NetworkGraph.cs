using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Networks;

/// <summary>
/// Connected-block graph for power, pipe and conveyor networks. Nodes are cells; an edge exists only when both
/// neighbours expose the facing side. A network id is the lowest packed member key, so ids are deterministic.
/// </summary>
public sealed partial class NetworkGraph
{
    /// <summary>Returned by <see cref="NetworkOf"/> for cells that belong to no network.</summary>
    public const long NoNetwork = -1;

    private readonly LongMap<NodeRecord> _nodes = new();
    private readonly LongMap<NetworkRecord> _networks = new();
    private readonly List<NetworkChange> _changes = new();
    private readonly List<NetworkRecord> _neighbours = new();
    private readonly int _maxNodesPerNetwork;

    /// <summary>Creates an empty graph whose networks may hold at most <paramref name="maxNodesPerNetwork"/> nodes.</summary>
    public NetworkGraph(int maxNodesPerNetwork = 65536)
    {
        if (maxNodesPerNetwork < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxNodesPerNetwork));
        }

        _maxNodesPerNetwork = maxNodesPerNetwork;
    }

    /// <summary>Total number of nodes across all networks.</summary>
    public int NodeCount => _nodes.Count;

    /// <summary>Number of networks.</summary>
    public int NetworkCount => _networks.Count;

    /// <summary>Upper bound on nodes in one network.</summary>
    public int MaxNodesPerNetwork => _maxNodesPerNetwork;

    /// <summary>Returns the network id of the node at <paramref name="cell"/>, or <see cref="NoNetwork"/>.</summary>
    public long NetworkOf(Int3 cell)
    {
        if (!NetworkCells.InRange(cell))
        {
            return NoNetwork;
        }

        return _nodes.TryGetValue(NetworkCells.Pack(cell), out NodeRecord rec) ? rec.Net.Id : NoNetwork;
    }

    /// <summary>Looks up a network snapshot by id.</summary>
    public bool TryGetNetwork(long id, out NetworkInfo info)
    {
        if (_networks.TryGetValue(id, out NetworkRecord net))
        {
            info = new NetworkInfo(net.Id, net.Keys.Count, (long[])net.Capacity.Clone());
            return true;
        }

        info = default;
        return false;
    }

    /// <summary>Fills <paramref name="dest"/> with all network ids in ascending order.</summary>
    public void GetNetworkIds(List<long> dest)
    {
        dest.Clear();
        foreach (KeyValuePair<long, NetworkRecord> pair in _networks)
        {
            dest.Add(pair.Key);
        }

        dest.Sort();
    }

    /// <summary>Fills <paramref name="dest"/> with the cells of network <paramref name="id"/> in key order.</summary>
    public void GetNetworkCells(long id, List<Int3> dest)
    {
        dest.Clear();
        if (!_networks.TryGetValue(id, out NetworkRecord net))
        {
            return;
        }

        for (int i = 0; i < net.Keys.Count; i++)
        {
            dest.Add(NetworkCells.Unpack(net.Keys[i]));
        }
    }

    /// <summary>Moves all pending change records into <paramref name="dest"/> and clears the internal queue.</summary>
    public void DrainChanges(List<NetworkChange> dest)
    {
        dest.AddRange(_changes);
        _changes.Clear();
    }
}
