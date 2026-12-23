using System;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;

namespace RedStrata.Replication;

public sealed partial class EntityMirror
{
    /// <summary>
    /// Decodes and applies one replication packet. Throws <see cref="WireFormatException"/> on malformed input,
    /// in which case the mirror is unchanged.
    /// </summary>
    /// <param name="packet">Bytes produced by <see cref="EntityReplicator.Build(ClientView, ByteWriter)"/>.</param>
    public ReplicationApplyResult Apply(ReadOnlySpan<byte> packet)
    {
        var r = new ByteReader(packet);
        ulong snapRaw = r.ReadU64();
        if (snapRaw == 0 || snapRaw > long.MaxValue) throw new WireFormatException("Invalid snapshot id.");
        ulong lastInput = r.ReadVarU64();
        int? waiting = ReplicationWire.ReadInputsWaiting(ref r);
        byte ownState = r.ReadU8();
        if (ownState > 1) throw new WireFormatException("Bad own state flag.");
        ulong intentsTaken = r.ReadVarU64();
        long snap = (long)snapRaw;

        _packet.Clear();
        _despawn.Clear();
        _despawned.Clear();
        ParseBody(ref r);
        r.ExpectEnd();

        if (snap <= LastApplied) return ReplicationApplyResult.Stale;

        CheckLimits();
        Validate();
        Commit();
        Remember(snap);
        if (ownState == 1)
        {
            LastInput = lastInput;
            InputsWaiting = waiting;
        }

        IntentsTaken = intentsTaken;
        return ReplicationApplyResult.Applied;
    }

    private void Remember(long snap)
    {
        long step = snap - LastApplied;
        AppliedBefore = LastApplied == 0 || step > ReplicationWire.AckBits
            ? 0
            : (uint)(((ulong)AppliedBefore << (int)step) | (1UL << (int)(step - 1)));
        LastApplied = snap;
    }

    private void ParseBody(ref ByteReader r)
    {
        int count = r.ReadCount(ReplicationWire.MaxEntitiesPerPacket);
        for (int i = 0; i < count; i++)
        {
            uint netId = r.ReadVarU32();
            if (netId == 0) throw new WireFormatException("Zero network id.");
            byte op = r.ReadU8();
            if (op != ReplicationWire.OpDespawn && op != ReplicationWire.OpUpsert)
                throw new WireFormatException("Unknown entity op.");
            if (_despawn.ContainsKey(netId) || _packet.ContainsEntity(netId))
                throw new WireFormatException("Duplicate entity record.");
            if (op == ReplicationWire.OpDespawn)
            {
                _despawn[netId] = 1;
                _despawned.Add(netId);
            }
            else
            {
                ParseComponents(ref r, netId);
            }
        }
    }

    private void ParseComponents(ref ByteReader r, uint netId)
    {
        int components = r.ReadCount(ReplicationWire.MaxComponentsPerEntity + 1); // the presence record is one more
        if (components == 0) throw new WireFormatException("Empty upsert.");
        for (int c = 0; c < components; c++)
        {
            byte codecId = r.ReadU8();
            ushort version = r.ReadU16();
            ReadOnlySpan<byte> blob = r.ReadBlob(ReplicationWire.MaxComponentBytes);
            if (codecId == ReplicationWire.PresenceCodec)
            {
                if (version != 0 || blob.Length != 0) throw new WireFormatException("Malformed presence record.");
                _packet.Add(netId, codecId, version, blob);
                continue;
            }
            if (codecId >= _registry.Count) throw new WireFormatException("Unknown codec id.");
            IComponentCodec codec = _registry[codecId];
            if ((codec.Flags & ComponentCodecFlags.Replicated) == 0)
                throw new WireFormatException("Codec is not replicated.");
            if (version == ReplicationWire.RemovedVersion)
            {
                if (blob.Length != 0) throw new WireFormatException("Malformed removal record.");
            }
            else if (version > codec.Version)
            {
                throw new WireFormatException("Component version too new.");
            }
            _packet.Add(netId, codecId, version, blob);
        }
    }

    /// <summary>
    /// Counts what the mirror would hold after the packet, and refuses an update of an entity that it neither holds nor gets.
    /// </summary>
    private void CheckLimits()
    {
        int entities = _held.Count;
        long bytes = _heldBytes;
        for (int i = 0; i < _despawned.Count; i++)
        {
            if (!_held.TryGetValue(_despawned[i], out int[] sizes)) continue;
            entities--;
            foreach (int size in sizes) bytes -= size;
        }

        uint last = 0;
        for (int i = 0; i < _packet.Count; i++)
        {
            RecordSet.Record rec = _packet.At(i);
            bool held = _held.TryGetValue(rec.NetId, out int[] sizes);
            if (!held && rec.NetId != last) // the records of an entity follow each other
            {
                if (!_packet.Contains(rec.NetId, ReplicationWire.PresenceCodec))
                    throw new WireFormatException("Update of an unknown entity.");
                entities++;
            }

            last = rec.NetId;
            if (rec.CodecId == ReplicationWire.PresenceCodec) continue;
            bytes += rec.Length - (held ? sizes[rec.CodecId] : 0);
        }

        if (entities > MaxEntities || bytes > ReplicationWire.MaxSnapshotBytes)
            throw new WireFormatException("The snapshot exceeds the limits.");
    }

    /// <summary>Dry-runs every staged record into the scratch world so malformed payloads fail before commit.</summary>
    private void Validate()
    {
        for (int i = 0; i < _packet.Count; i++)
        {
            RecordSet.Record rec = _packet.At(i);
            if (rec.CodecId == ReplicationWire.PresenceCodec || rec.Version == ReplicationWire.RemovedVersion) continue;
            IComponentCodec codec = _registry[rec.CodecId];
            var br = new ByteReader(_packet.BytesOf(in rec));
            codec.Read(_probe, _probeEntity, ref br, rec.Version);
            br.ExpectEnd();
        }
    }

    private void Commit()
    {
        for (int i = 0; i < _despawned.Count; i++)
        {
            uint netId = _despawned[i];
            if (!_held.TryGetValue(netId, out int[] sizes)) continue;
            foreach (int size in sizes) _heldBytes -= size;
            _held.Remove(netId);
            _freeSizes.Push(sizes);
            if (World.TryGetByNetId(netId, out Entity gone)) World.Destroy(gone);
        }

        for (int i = 0; i < _packet.Count; i++)
        {
            RecordSet.Record rec = _packet.At(i);
            int[] sizes = SizesOf(rec.NetId);
            Entity e = EnsureEntity(rec.NetId);
            if (rec.CodecId == ReplicationWire.PresenceCodec) continue;
            _heldBytes += rec.Length - sizes[rec.CodecId];
            sizes[rec.CodecId] = rec.Length;
            IComponentCodec codec = _registry[rec.CodecId];
            if (rec.Version == ReplicationWire.RemovedVersion)
            {
                codec.Remove(World, e);
                continue;
            }
            var br = new ByteReader(_packet.BytesOf(in rec));
            codec.Read(World, e, ref br, rec.Version);
        }
    }

    private int[] SizesOf(uint netId)
    {
        if (_held.TryGetValue(netId, out int[] sizes)) return sizes;
        if (_freeSizes.TryPop(out int[]? free)) Array.Clear(free);
        sizes = free ?? new int[_registry.Count];
        _held[netId] = sizes;
        return sizes;
    }

    private Entity EnsureEntity(uint netId)
    {
        if (World.TryGetByNetId(netId, out Entity e)) return e;
        e = World.Create();
        World.Add(e, new NetId { Value = netId });
        return e;
    }
}
