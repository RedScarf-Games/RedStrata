using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RedStrata.Entities;

public sealed partial class EntityWorld
{
    private readonly Dictionary<ulong, Entity> _byPersistent = new();
    private readonly Dictionary<uint, Entity> _byNet = new();
    private uint _nextNetId = 1;

    /// <summary>Finds the entity with the given persistent id.</summary>
    public bool TryGetByPersistentId(ulong id, out Entity e) => _byPersistent.TryGetValue(id, out e);

    /// <summary>Finds the entity with the given network id.</summary>
    public bool TryGetByNetId(uint id, out Entity e) => _byNet.TryGetValue(id, out e);

    /// <summary>
    /// Gives an entity a <see cref="NetId"/> and returns it. One that it has already stays. The ids count up from 1 and none is given
    /// twice; ids that the game set itself are left out.
    /// </summary>
    public uint AssignNetId(Entity e)
    {
        if (TryGet(e, out NetId known)) return known.Value;
        while (_byNet.ContainsKey(_nextNetId)) _nextNetId++;
        Add(e, new NetId(_nextNetId));
        return _nextNetId++;
    }

    /// <summary>Throws when the incoming id is already held by another entity.</summary>
    private void ValidateIds(int ti, ReadOnlySpan<byte> data)
    {
        if (ti == TypeIndex<PersistentId>.Value)
        {
            ulong id = MemoryMarshal.Read<PersistentId>(data).Value;
            if (_byPersistent.ContainsKey(id))
            {
                throw new InvalidOperationException("PersistentId " + id + " is already in use.");
            }
        }
        else if (ti == TypeIndex<NetId>.Value)
        {
            uint id = MemoryMarshal.Read<NetId>(data).Value;
            if (_byNet.ContainsKey(id))
            {
                throw new InvalidOperationException("NetId " + id + " is already in use.");
            }
        }
    }

    private void BindIds(Entity e, int ti, ReadOnlySpan<byte> data)
    {
        if (ti == TypeIndex<PersistentId>.Value)
        {
            _byPersistent[MemoryMarshal.Read<PersistentId>(data).Value] = e;
        }
        else if (ti == TypeIndex<NetId>.Value)
        {
            _byNet[MemoryMarshal.Read<NetId>(data).Value] = e;
        }
    }

    /// <summary>Removes the map entry of an id component the entity is about to lose or overwrite.</summary>
    private void ForgetIdsFor(Entity e, int ti)
    {
        Archetype a = _archOf[e.Index]!;
        int col = a.ColumnOf(ti);
        if (col < 0)
        {
            return;
        }
        int size = a.Sizes[col];
        ReadOnlySpan<byte> bytes = _chunkOf[e.Index]!.Columns[col].AsSpan(_rowOf[e.Index] * size, size);
        if (ti == TypeIndex<PersistentId>.Value)
        {
            ulong id = MemoryMarshal.Read<PersistentId>(bytes).Value;
            if (_byPersistent.TryGetValue(id, out Entity owner) && owner == e)
            {
                _byPersistent.Remove(id);
            }
        }
        else if (ti == TypeIndex<NetId>.Value)
        {
            uint id = MemoryMarshal.Read<NetId>(bytes).Value;
            if (_byNet.TryGetValue(id, out Entity owner) && owner == e)
            {
                _byNet.Remove(id);
            }
        }
    }
}
