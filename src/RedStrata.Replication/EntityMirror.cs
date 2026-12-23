using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;

namespace RedStrata.Replication;

/// <summary>Result of applying one replication packet on the client.</summary>
public enum ReplicationApplyResult
{
    /// <summary>The packet was committed to the mirror.</summary>
    Applied,
    /// <summary>The packet is not newer than the mirror state and was ignored. Do not acknowledge it.</summary>
    Stale,
}

/// <summary>
/// Client-side mirror of replicated entities. It changes only by what a packet says: an entity or component that a packet does
/// not name stays, and an entity goes only by a despawn record. Packets are fully decoded and validated
/// into a scratch world before the live world is touched, so a failed apply leaves the mirror unchanged.
/// </summary>
public sealed partial class EntityMirror
{
    private readonly ComponentCodecRegistry _registry;
    private readonly EntityWorld _probe = new();
    private readonly Entity _probeEntity;
    private readonly RecordSet _packet = new();
    private readonly LongMap<int> _despawn = new(64);
    private readonly List<uint> _despawned = new();

    /// <summary>The entities that the mirror holds, each with the byte size of its components by codec id.</summary>
    private readonly LongMap<int[]> _held = new(64);
    private readonly Stack<int[]> _freeSizes = new();
    private long _heldBytes;

    /// <summary>Creates a mirror that writes replicated components into <paramref name="world"/>.</summary>
    /// <param name="registry">Frozen codec registry shared with the server.</param>
    /// <param name="world">The client world that receives mirrored entities.</param>
    public EntityMirror(ComponentCodecRegistry registry, EntityWorld world)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(world);
        if (!registry.IsFrozen) throw new InvalidOperationException("Codec registry must be frozen.");
        _registry = registry;
        World = world;
        _probeEntity = _probe.Create();
    }

    /// <summary>The client world holding mirrored entities.</summary>
    public EntityWorld World { get; }

    /// <summary>Snapshot id of the last committed packet, or 0 if none.</summary>
    public long LastApplied { get; private set; }

    /// <summary>
    /// Which of the 32 snapshots before <see cref="LastApplied"/> were applied too: bit i stands for
    /// <c>LastApplied - 1 - i</c>. It goes with the acknowledgement.
    /// </summary>
    public uint AppliedBefore { get; private set; }

    /// <summary>
    /// Number of the last input of this client that the own entity shows, 0 for none. It comes from the last applied snapshot that
    /// held all of the own entity that was not confirmed, so it may be older than <see cref="LastApplied"/>. It is above
    /// <see cref="Session.ClientSession.LastInputSent"/> while the server repeats the last input because no new one came.
    /// </summary>
    public ulong LastInput { get; private set; }

    /// <summary>Inputs that waited on the server after <see cref="LastInput"/>; null while it used none, below 0 while it repeated.</summary>
    public int? InputsWaiting { get; private set; }

    /// <summary>Intents of this client that the server had taken for <see cref="LastApplied"/>.</summary>
    public ulong IntentsTaken { get; private set; }

    /// <summary>Upper bound on the entities that the mirror holds. A server that exceeds it sends malformed packets.</summary>
    public int MaxEntities { get; init; } = ReplicationWire.MaxEntitiesPerPacket;

    /// <summary>Looks up the mirrored entity for a network id.</summary>
    public bool TryGetEntity(uint netId, out Entity entity) => World.TryGetByNetId(netId, out entity);
}
