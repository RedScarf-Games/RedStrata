using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Networks;

public sealed partial class NetworkGraph
{
    private readonly List<long> _seeds = new();
    private readonly List<long> _queue = new();
    private readonly HashSet<long> _visited = new();
    private readonly List<NetworkRecord> _parts = new();

    /// <summary>
    /// Removes the node at <paramref name="cell"/>. The affected network is rebuilt by a breadth-first walk from the
    /// removed node's former neighbours; it splits into one network per connected part. Returns false when no node
    /// exists at the cell.
    /// </summary>
    public bool RemoveNode(Int3 cell)
    {
        if (!NetworkCells.InRange(cell))
        {
            return false;
        }

        long key = NetworkCells.Pack(cell);
        if (!_nodes.TryGetValue(key, out NodeRecord rec))
        {
            return false;
        }

        NetworkRecord net = rec.Net;
        long oldId = net.Id;

        _seeds.Clear();
        for (int s = 0; s < 6; s++)
        {
            Int3 other = NetworkCells.Step(cell, s);
            if (!NetworkCells.InRange(other))
            {
                continue;
            }

            long otherKey = NetworkCells.Pack(other);
            if (_nodes.TryGetValue(otherKey, out NodeRecord nb) && NetworkCells.Connects(rec.Mask, nb.Mask, s))
            {
                _seeds.Add(otherKey);
            }
        }

        net.Keys.RemoveAt(net.Keys.BinarySearch(key));
        net.Capacity[rec.Kind] -= rec.Capacity;
        _nodes.Remove(key);
        _networks.Remove(oldId);

        if (net.Keys.Count == 0)
        {
            _changes.Add(new NetworkChange(NetworkChangeKind.Removed, oldId, NoNetwork, 0));
            return true;
        }

        _seeds.Sort();
        _visited.Clear();
        _parts.Clear();
        for (int i = 0; i < _seeds.Count; i++)
        {
            if (!_visited.Add(_seeds[i]))
            {
                continue;
            }

            _parts.Add(CollectComponent(_seeds[i]));
        }

        if (_parts.Count == 1)
        {
            NetworkRecord only = _parts[0];
            _networks[only.Id] = only;
            long newId = only.Id;
            int count = only.Keys.Count;
            if (newId == oldId)
            {
                _changes.Add(new NetworkChange(NetworkChangeKind.Updated, newId, NoNetwork, count));
            }
            else
            {
                _changes.Add(new NetworkChange(NetworkChangeKind.Renamed, newId, oldId, count));
            }

            return true;
        }

        for (int i = 0; i < _parts.Count; i++)
        {
            NetworkRecord part = _parts[i];
            _networks[part.Id] = part;
            _changes.Add(new NetworkChange(NetworkChangeKind.Split, oldId, part.Id, part.Keys.Count));
        }

        return true;
    }

    /// <summary>Breadth-first walk from <paramref name="start"/>; marks every reached key in the visited set.</summary>
    private NetworkRecord CollectComponent(long start)
    {
        _queue.Clear();
        _queue.Add(start);
        _visited.Add(start);
        var part = new NetworkRecord(start, _queue.Capacity);

        for (int qi = 0; qi < _queue.Count; qi++)
        {
            long k = _queue[qi];
            _nodes.TryGetValue(k, out NodeRecord n);
            part.Keys.Add(k);
            part.Capacity[n.Kind] += n.Capacity;
            Int3 cell = NetworkCells.Unpack(k);

            for (int s = 0; s < 6; s++)
            {
                if ((n.Mask & (1 << s)) == 0)
                {
                    continue;
                }

                Int3 other = NetworkCells.Step(cell, s);
                if (!NetworkCells.InRange(other))
                {
                    continue;
                }

                long otherKey = NetworkCells.Pack(other);
                if (_nodes.TryGetValue(otherKey, out NodeRecord nb) &&
                    NetworkCells.Connects(n.Mask, nb.Mask, s) && _visited.Add(otherKey))
                {
                    _queue.Add(otherKey);
                }
            }
        }

        part.Keys.Sort();
        part.Id = part.Keys[0];
        for (int i = 0; i < part.Keys.Count; i++)
        {
            long memberKey = part.Keys[i];
            _nodes.TryGetValue(memberKey, out NodeRecord member);
            member.Net = part;
            _nodes[memberKey] = member;
        }

        return part;
    }
}
