using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Entities.Spatial;

namespace RedStrata.Replication;

/// <summary>Returns the world position used for interest management of an entity.</summary>
public delegate Double3 ReplicationPositionSource(Entity entity);

/// <summary>
/// Server-side replicator. Assigns network ids, tracks entity positions in a spatial index,
/// and builds per-client packets with what each client has not confirmed yet. A client changes only by what a packet says.
/// Call <see cref="Tick"/> once per simulation tick, then <see cref="Build(ClientView, ByteWriter)"/> per client.
/// </summary>
/// <remarks>
/// An entity record holds its components that changed or are not confirmed. A new entity needs all of them in one packet. Later,
/// and when an entity returns that the client may still hold, what does not fit one packet goes in parts, the longest waiting
/// first. A new entity above the whole byte budget, a component that no packet holds and a component above 4096 bytes are never
/// sent; the client keeps what it last got. Such entities, and an own entity whose records do not fit one packet (the client
/// may never get all of it, and its LastInput stops), are counted in
/// <see cref="OversizedEntities"/> and listed once by <see cref="TryTakeOversized"/>. The own entity goes first, but one that
/// waited 20 snapshots because it does not fit beside it goes ahead of it, in at most one snapshot of 8.
/// </remarks>
public sealed partial class EntityReplicator
{
    private readonly ComponentCodecRegistry _registry;
    private readonly EntityWorld _world;
    private readonly ReplicationPositionSource _positionOf;
    private readonly ReplicationOptions _options;
    private readonly int[] _replicated;
    private readonly QueryView _netQuery;
    private readonly SpatialIndex _index = new(64.0);
    private readonly List<ulong> _indexed = new();
    private readonly LongMap<Entity> _live = new(64);
    private readonly List<ulong> _nearest = new();
    private readonly uint[] _candIds;
    private readonly int[] _candPrio;
    private readonly LongMap<int> _candSet = new(64);
    private readonly Unit[] _units;
    private Part[] _parts = new Part[64];
    private readonly int[] _slotOf = new int[ReplicationWire.PresenceCodec];
    private readonly LongMap<int> _oversized = new();
    private readonly List<uint> _unreported = new();
    private readonly List<long> _forgotten = new();
    private readonly ByteWriter _body = new();
    private readonly ByteWriter _staged = new();
    private readonly ByteWriter _valueWriter = new();

    /// <summary>Creates a replicator over a frozen codec registry.</summary>
    public EntityReplicator(ComponentCodecRegistry registry, EntityWorld world, ReplicationPositionSource positionOf, ReplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(positionOf);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (!registry.IsFrozen) throw new InvalidOperationException("Codec registry must be frozen.");
        if (registry.Count > 255) throw new ArgumentException("Too many codecs for one-byte ids.", nameof(registry));

        var ids = new int[registry.Count];
        int n = 0;
        for (int i = 0; i < registry.Count; i++)
            if ((registry[i].Flags & ComponentCodecFlags.Replicated) != 0) ids[n++] = i;
        if (n > ReplicationWire.MaxComponentsPerEntity)
            throw new ArgumentException("Too many replicated codecs.", nameof(registry));
        _replicated = new int[n];
        Array.Copy(ids, _replicated, n);
        for (int i = 0; i < n; i++) _slotOf[_replicated[i]] = i;

        _registry = registry;
        _world = world;
        _positionOf = positionOf;
        _options = options;
        _netQuery = world.Query().With<NetId>().Build();
        _candIds = new uint[options.NearestK + 2];
        _candPrio = new int[options.NearestK + 2];
        _units = new Unit[options.NearestK + 2];
    }

    /// <summary>Entities that were too large for a packet, each counted once.</summary>
    public long OversizedEntities { get; private set; }

    /// <summary>
    /// Takes one entity that was found too large for a packet since the last call, so the host can log it. <paramref name="bytes"/>
    /// is the size of the entity record that does not fit.
    /// </summary>
    public bool TryTakeOversized(out uint netId, out int bytes)
    {
        netId = 0;
        bytes = 0;
        if (_unreported.Count == 0) return false;
        netId = _unreported[^1];
        _unreported.RemoveAt(_unreported.Count - 1);
        _oversized.TryGetValue(netId, out bytes);
        return true;
    }

    /// <inheritdoc cref="EntityWorld.AssignNetId"/>
    public uint AssignNetId(Entity entity) => _world.AssignNetId(entity);

    /// <summary>Refreshes the spatial index from current entity positions. Call once per tick.</summary>
    public void Tick()
    {
        _live.Clear();
        foreach (var row in _netQuery.Each<NetId>())
            _live[row.C1.Value] = row.Entity;

        for (int i = _indexed.Count - 1; i >= 0; i--)
        {
            ulong id = _indexed[i];
            if (_live.ContainsKey((long)id)) continue;
            _index.Remove(id);
            _indexed.RemoveAt(i);
        }

        _forgotten.Clear();
        foreach (KeyValuePair<long, int> kv in _oversized)
            if (!_live.ContainsKey(kv.Key)) _forgotten.Add(kv.Key);
        for (int i = 0; i < _forgotten.Count; i++) _oversized.Remove(_forgotten[i]);

        foreach (KeyValuePair<long, Entity> kv in _live)
        {
            ulong id = (ulong)kv.Key;
            Double3 pos = _positionOf(kv.Value);
            if (_index.Contains(id)) _index.Update(id, pos);
            else
            {
                _index.Insert(id, pos);
                _indexed.Add(id);
            }
        }
    }
}
