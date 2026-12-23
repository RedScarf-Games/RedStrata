using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Networks;

public sealed partial class NetworkGraph
{
    /// <summary>
    /// Adds a node and merges it with every adjacent network it connects to. Returns false (and reports
    /// <see cref="NetworkChangeKind.Overflow"/>) when the merged network would exceed the configured bound,
    /// or when the cell is occupied, out of range, or the arguments are invalid.
    /// </summary>
    public bool AddNode(Int3 cell, byte kind, long capacity, byte mask)
    {
        if (!NetworkCells.InRange(cell) || kind >= NetworkCells.KindCount || capacity < 0 ||
            (mask & ~NetworkCells.AllSides) != 0)
        {
            return false;
        }

        long key = NetworkCells.Pack(cell);
        if (_nodes.ContainsKey(key))
        {
            return false;
        }

        _neighbours.Clear();
        int total = 1;
        for (int s = 0; s < 6; s++)
        {
            if ((mask & (1 << s)) == 0)
            {
                continue;
            }

            Int3 other = NetworkCells.Step(cell, s);
            if (!NetworkCells.InRange(other) ||
                !_nodes.TryGetValue(NetworkCells.Pack(other), out NodeRecord nb) ||
                !NetworkCells.Connects(mask, nb.Mask, s) || _neighbours.Contains(nb.Net))
            {
                continue;
            }

            _neighbours.Add(nb.Net);
            total += nb.Net.Keys.Count;
        }

        if (total > _maxNodesPerNetwork)
        {
            _changes.Add(new NetworkChange(NetworkChangeKind.Overflow, MinId(key), NoNetwork, total));
            return false;
        }

        bool isNew = _neighbours.Count == 0;
        NetworkRecord host = isNew ? new NetworkRecord(key, 1) : Largest();
        long oldId = host.Id;
        int absorbed = 0;
        if (!isNew)
        {
            for (int i = 0; i < _neighbours.Count; i++)
            {
                NetworkRecord other = _neighbours[i];
                if (ReferenceEquals(other, host))
                {
                    continue;
                }

                _networks.Remove(other.Id);
                for (int k = 0; k < other.Keys.Count; k++)
                {
                    long memberKey = other.Keys[k];
                    _nodes.TryGetValue(memberKey, out NodeRecord member);
                    member.Net = host;
                    _nodes[memberKey] = member;
                    host.Keys.Add(memberKey);
                }

                for (int c = 0; c < NetworkCells.KindCount; c++)
                {
                    host.Capacity[c] += other.Capacity[c];
                }

                absorbed++;
            }
        }

        _nodes[key] = new NodeRecord { Kind = kind, Mask = mask, Capacity = capacity, Net = host };
        host.Capacity[kind] += capacity;
        if (absorbed == 0)
        {
            host.Keys.Insert(~host.Keys.BinarySearch(key), key);
        }
        else
        {
            host.Keys.Add(key);
            host.Keys.Sort();
        }

        long newId = host.Keys[0];
        if (!isNew)
        {
            _networks.Remove(oldId);
        }

        host.Id = newId;
        _networks[newId] = host;

        int count = host.Keys.Count;
        if (isNew)
        {
            _changes.Add(new NetworkChange(NetworkChangeKind.Created, newId, NoNetwork, count));
            return true;
        }

        for (int i = 0; i < _neighbours.Count; i++)
        {
            if (!ReferenceEquals(_neighbours[i], host))
            {
                _changes.Add(new NetworkChange(NetworkChangeKind.Merged, newId, _neighbours[i].Id, count));
            }
        }

        if (newId != oldId)
        {
            _changes.Add(new NetworkChange(NetworkChangeKind.Renamed, newId, oldId, count));
        }
        else if (absorbed == 0)
        {
            _changes.Add(new NetworkChange(NetworkChangeKind.Updated, newId, NoNetwork, count));
        }

        return true;
    }

    private long MinId(long key)
    {
        long id = key;
        for (int i = 0; i < _neighbours.Count; i++)
        {
            if (_neighbours[i].Id < id)
            {
                id = _neighbours[i].Id;
            }
        }

        return id;
    }

    private NetworkRecord Largest()
    {
        NetworkRecord best = _neighbours[0];
        for (int i = 1; i < _neighbours.Count; i++)
        {
            NetworkRecord candidate = _neighbours[i];
            if (candidate.Keys.Count > best.Keys.Count ||
                (candidate.Keys.Count == best.Keys.Count && candidate.Id < best.Id))
            {
                best = candidate;
            }
        }

        return best;
    }
}
