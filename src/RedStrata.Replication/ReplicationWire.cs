using System;
using RedStrata.Core.Serialization;
using RedStrata.Replication.Session;

namespace RedStrata.Replication;

/// <summary>
/// Wire constants shared by server and client.
/// Packet layout: u64 snapshotId, varu64 number of the last used input of the client (0 = none),
/// u8 inputs that wait after it + 64 (255 = the server uses none),
/// u8 own state complete (1 = the packet holds every record of the own entity that is changed or unconfirmed, or there is no
/// own entity; 0 = not, and the client keeps the number and the waiting inputs that it has; other values are malformed),
/// varu64 intents of the client that the server has taken,
/// varu32 entityCount, then entity records.
/// Entity record: varu32 netId, u8 op. Upsert (op 0) carries varu32 componentCount and component
/// records (u8 codecId, u16 version, blob). Despawn (op 1) has no payload.
/// Presence record: codecId <see cref="PresenceCodec"/>, version 0, empty blob. It marks the entity as
/// existing, so an upsert with zero components still spawns it. Every upsert of an entity that the client
/// does not hold has one.
/// Removal record: a real codecId with version <see cref="RemovedVersion"/> and empty blob.
/// It removes that component from the entity on the client.
/// What a packet does not name stays on the client as it is, also the components of an upserted entity.
/// The client acknowledges with the newest applied snapshot id and a mask of the <see cref="AckBits"/> before it
/// (bit i = newest - 1 - i was applied).
/// </summary>
internal static class ReplicationWire
{
    /// <summary>Snapshots per client whose entities the server remembers until they are acknowledged.</summary>
    public const int SentHistory = 256;

    /// <summary>Snapshots before the newest one that an acknowledgement names.</summary>
    public const int AckBits = 32;

    /// <summary>Upper bound on entity records in one packet.</summary>
    public const int MaxEntitiesPerPacket = 4096;

    /// <summary>Upper bound on replicated components per entity. A record list may hold the presence record on top.</summary>
    public const int MaxComponentsPerEntity = 64;

    /// <summary>Upper bound on all component values that a client keeps.</summary>
    public const int MaxSnapshotBytes = 1 << 20;

    /// <summary>Upper bound on one encoded component blob.</summary>
    public const int MaxComponentBytes = 4096;

    /// <summary>Entity record op: create or update the listed components.</summary>
    public const byte OpUpsert = 0;

    /// <summary>Entity record op: remove the entity from the client.</summary>
    public const byte OpDespawn = 1;

    /// <summary>Reserved codec id marking entity presence. Never a registered codec (registry ids are 0..254).</summary>
    public const byte PresenceCodec = 255;

    /// <summary>Reserved component version marking a removed component (tombstone, empty blob).</summary>
    public const ushort RemovedVersion = 0xFFFF;

    /// <summary>Bytes reserved for the packet header when budgeting body bytes.</summary>
    public const int HeaderReserve = 32;

    /// <summary>Priority accumulator ceiling.</summary>
    public const int MaxPriority = 1 << 24;

    private const byte NoInputs = 255;

    /// <summary>Writes the inputs that wait on the server, null for none in use.</summary>
    public static void WriteInputsWaiting(ByteWriter w, int? waiting)
    {
        const int Max = SessionMessages.MaxInputsWaiting;
        w.WriteU8(waiting is int n ? (byte)(Math.Clamp(n, -Max, Max) + Max) : NoInputs);
    }

    /// <summary>Reads what <see cref="WriteInputsWaiting"/> wrote.</summary>
    public static int? ReadInputsWaiting(ref ByteReader r)
    {
        const int Max = SessionMessages.MaxInputsWaiting;
        byte b = r.ReadU8();
        if (b == NoInputs) return null;
        if (b > 2 * Max) throw new WireFormatException("Bad count of waiting inputs.");
        return b - Max;
    }
}
