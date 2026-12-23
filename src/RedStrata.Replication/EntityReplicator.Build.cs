using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;

namespace RedStrata.Replication;

public sealed partial class EntityReplicator
{
    /// <summary>One record of a candidate in <see cref="_staged"/>.</summary>
    private struct Part
    {
        public int Offset;
        public int Length;

        /// <summary>Index of the replicated codec, -1 for the presence record.</summary>
        public int Slot;
        public ushort Version;

        /// <summary>Bytes of the value, at the end of the record.</summary>
        public int ValueLength;

        /// <summary>Probably still on its way.</summary>
        public bool Repeat;
        public long LastSent;

        /// <summary>It goes into the packet.</summary>
        public bool Chosen;
    }

    /// <summary>What a candidate has to send: records in <see cref="_parts"/>, in the order in which they get a place.</summary>
    private struct Unit
    {
        public int First;

        /// <summary>0 when there is nothing to send, or it went into the packet.</summary>
        public int Count;

        /// <summary>A new entity that no packet can hold.</summary>
        public bool Dropped;

        /// <summary>Bytes of the entity record with all parts.</summary>
        public int Length;

        /// <summary>Bytes of the smallest entity record that brings the first part.</summary>
        public int Smallest;

        /// <summary>A packet may hold some of the parts.</summary>
        public bool Divisible;

        /// <summary>The entity was never sent.</summary>
        public bool New;

        /// <summary>Only parts that are probably still on their way.</summary>
        public bool Repeat;
    }

    /// <summary>Snapshots that an entity waits for a place beside the own one before it goes first.</summary>
    private const int BlockedPatience = 20;

    /// <summary>At most one snapshot in this many leaves out something of the own entity.</summary>
    private const int OwnSpacing = 8;

    private int _candCount;
    private int _records;
    private int _partCount;

    /// <summary>Snapshots that are probably still on their way.</summary>
    private long _delay;

    /// <summary>
    /// Writes a packet for one client into <paramref name="output"/> (which is reset first) and returns its snapshot id, or 0 with
    /// an empty output when the view is <see cref="ClientView.Unresponsive"/>. The packet holds, as far as the budget allows,
    /// the despawns and component values that the client has not confirmed.
    /// </summary>
    public long Build(ClientView view, ByteWriter output) => Build(view, output, _options.ByteBudget);

    /// <summary>
    /// As <see cref="Build(ClientView, ByteWriter)"/>, with a per-call byte budget for this packet
    /// (including header reserve). <paramref name="byteBudget"/> must be within 256..65536.
    /// </summary>
    public long Build(ClientView view, ByteWriter output, int byteBudget)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(output);
        if (byteBudget < 256 || byteBudget > 65536)
            throw new ArgumentOutOfRangeException(nameof(byteBudget), byteBudget, "Byte budget must be within 256..65536.");

        output.Reset();
        if (view.Unresponsive) return 0;
        CollectCandidates(view);
        view.Follow(_candIds.AsSpan(0, _candCount), _candSet);
        if (view.Unresponsive) return 0;

        long id = view.NextSnapshotId++;
        view.Open(id);
        _body.Reset();
        _records = 0;
        int budget = byteBudget - ReplicationWire.HeaderReserve;
        uint owner = view.OwnerNetId;
        // Before the first acknowledgement every snapshot may still be on its way.
        _delay = view.LastAcknowledged == 0 ? id - 1 : view.AckDelay;
        Stage(view, id, budget);

        // The own entity goes first, unless another one never fits beside it.
        int blocked = LongestBlocked(view, id);
        bool blockedWent = false;
        if (blocked >= 0)
        {
            int records = _records;
            Emit(view, blocked, id, budget);
            blockedWent = _records > records;
        }

        bool ownComplete = true;
        int before = _body.Length;
        for (int c = 0; c < _candCount; c++)
        {
            if (_candIds[c] == owner) ownComplete = Emit(view, c, id, budget);
        }

        NoteBlocked(view, id, budget, _body.Length - before);
        if (blockedWent && !ownComplete) view.LastWithoutOwn = id;

        EmitDespawns(view, id, budget, repeats: false);

        int newBytes = 0;
        bool changeWaits = false;
        for (int c = 0; c < _candCount; c++)
        {
            ref Unit unit = ref _units[c];
            if (unit.Count == 0 || unit.Repeat || _candIds[c] == owner) continue;
            if (!unit.New)
            {
                changeWaits |= !Emit(view, c, id, budget);
                continue;
            }

            // Half of the packet stays for those that change.
            int length = unit.Length;
            if (newBytes != 0 && newBytes + length > budget / 2) continue;
            if (Emit(view, c, id, budget)) newBytes += length;
        }

        // Nothing else needs the other half.
        for (int c = 0; c < _candCount && !changeWaits; c++)
        {
            if (_units[c].New && _candIds[c] != owner) Emit(view, c, id, budget);
        }

        EmitDespawns(view, id, budget, repeats: true);
        for (int c = 0; c < _candCount; c++)
        {
            if (_units[c].Repeat && _candIds[c] != owner) Emit(view, c, id, budget);
        }

        output.WriteU64((ulong)id);
        output.WriteVarU64(view.LastInput);
        ReplicationWire.WriteInputsWaiting(output, view.InputsWaiting);
        // LastInput belongs to the state of the own entity, so the client takes it only with all of that state.
        output.WriteU8(ownComplete ? (byte)1 : (byte)0);
        output.WriteVarU64(view.IntentsTaken);
        output.WriteVarU32((uint)_records);
        output.WriteBytes(_body.WrittenSpan);
        return id;
    }

    /// <summary>The candidate that has waited too long for a place beside the own entity, -1 for none or not yet.</summary>
    private int LongestBlocked(ClientView view, long id)
    {
        if (view.Blocked.Count == 0 || id - view.LastWithoutOwn < OwnSpacing) return -1;
        int found = -1;
        long oldest = id - BlockedPatience;
        for (int c = 0; c < _candCount; c++)
        {
            if (_units[c].Count == 0 || !view.Blocked.TryGetValue(_candIds[c], out long since)) continue;
            if (since > oldest || (found >= 0 && since == oldest)) continue;
            oldest = since;
            found = c;
        }

        return found;
    }

    private void NoteBlocked(ClientView view, long id, int budget, int ownBytes)
    {
        if (ownBytes == 0) return;
        for (int c = 0; c < _candCount; c++)
        {
            ref Unit unit = ref _units[c];
            if (unit.Count == 0 || unit.Repeat || _candIds[c] == view.OwnerNetId || unit.Smallest <= budget - ownBytes) continue;
            ref long since = ref view.Blocked.GetValueRefOrAddDefault(_candIds[c], out bool existed);
            if (!existed) since = id;
        }
    }

    /// <summary>Finds the entities for the client and the order in which they get a place in the packet.</summary>
    private void CollectCandidates(ClientView view)
    {
        _candCount = 0;
        _candSet.Clear();
        int k = _options.NearestK;
        _nearest.Clear();
        _index.Nearest(view.Position, k, _options.InterestRadius, _nearest);
        for (int i = 0; i < _nearest.Count && i < k; i++)
        {
            uint nid = (uint)_nearest[i];
            AddCandidate(nid, AddPriority(view, nid, k - i));
        }
        uint owner = view.OwnerNetId;
        if (owner != 0 && _live.ContainsKey(owner) && !_candSet.ContainsKey(owner))
            AddCandidate(owner, AddPriority(view, owner, k + 1));

        // Forgets the entities that left, or the table would grow as long as the client stays.
        if (view.Priority.Count == _candCount) return;
        view.Priority.Clear();
        for (int c = 0; c < _candCount; c++) view.Priority[_candIds[c]] = _candPrio[c];

        if (view.Blocked.Count == 0) return;
        _forgotten.Clear();
        foreach (KeyValuePair<long, long> kv in view.Blocked)
            if (!_candSet.ContainsKey(kv.Key)) _forgotten.Add(kv.Key);
        for (int i = 0; i < _forgotten.Count; i++) view.Blocked.Remove(_forgotten[i]);
    }

    private static int AddPriority(ClientView view, uint nid, int weight)
    {
        ref int p = ref view.Priority.GetValueRefOrAddDefault(nid, out _);
        long sum = (long)p + weight;
        p = sum > ReplicationWire.MaxPriority ? ReplicationWire.MaxPriority : (int)sum;
        return p;
    }

    private void AddCandidate(uint nid, int prio)
    {
        _candSet[nid] = 1;
        // Insertion sort: priority descending, then netId ascending.
        int i = _candCount++;
        while (i > 0 && (_candPrio[i - 1] < prio || (_candPrio[i - 1] == prio && _candIds[i - 1] > nid)))
        {
            _candPrio[i] = _candPrio[i - 1];
            _candIds[i] = _candIds[i - 1];
            i--;
        }
        _candPrio[i] = prio;
        _candIds[i] = nid;
    }

    /// <summary>Writes the records of each candidate that has something to send.</summary>
    private void Stage(ClientView view, long id, int budget)
    {
        _staged.Reset();
        _partCount = 0;
        for (int c = 0; c < _candCount; c++)
        {
            ref Unit unit = ref _units[c];
            unit = default;
            uint nid = _candIds[c];
            if (!_live.TryGetValue(nid, out Entity e)) continue;
            EntityState? state = view.StateOf(nid);
            int first = _partCount;
            bool tooLarge = StageRecords(e, state, nid == view.OwnerNetId, id);
            if (_partCount == first)
            {
                view.Priority[nid] = 0;
                view.Blocked.Remove(nid);
                continue;
            }

            int header = VarBytes(nid) + 2;
            int length = header;
            for (int i = first; i < _partCount; i++) length += _parts[i].Length;
            // The client may still hold an entity that returned, so it is not new: it has to get the changes, whatever its size.
            bool isNew = state is null;
            if (nid == view.OwnerNetId && length > budget) ReportOversized(nid, length);
            if (isNew && (tooLarge || length > budget))
            {
                ReportOversized(nid, length);
                _partCount = first;
                unit.Dropped = true;
                continue;
            }

            // Split only when all of them can never go together, so that the components of an entity are of one tick.
            bool divisible = !isNew && length > budget;
            int presence = state is null || !state.PresenceConfirmed ? _parts[first].Length : 0;
            int values = presence == 0 ? first : first + 1;

            // Drops what no packet can hold.
            int kept = values;
            for (int i = values; i < _partCount; i++)
            {
                Part part = _parts[i];
                int alone = header + presence + part.Length;
                if (part.ValueLength > ReplicationWire.MaxComponentBytes || alone > budget)
                {
                    ReportOversized(nid, alone);
                    length -= part.Length;
                    continue;
                }

                // Insertion sort: what is due first, then the longest waiting first.
                int at = kept++;
                while (at > values && Before(part, _parts[at - 1]))
                {
                    _parts[at] = _parts[at - 1];
                    at--;
                }

                _parts[at] = part;
            }

            _partCount = kept;
            if (kept == first) continue;

            bool repeat = true;
            for (int i = first; i < kept; i++) repeat &= _parts[i].Repeat;
            unit.First = first;
            unit.Count = kept - first;
            unit.Length = length;
            unit.Smallest = divisible && kept > values ? header + presence + _parts[values].Length : length;
            unit.Divisible = divisible;
            unit.New = isNew;
            unit.Repeat = repeat;
        }
    }

    private static bool Before(in Part a, in Part b) => a.Repeat != b.Repeat ? b.Repeat : a.LastSent < b.LastSent;

    private static int VarBytes(uint value)
    {
        int bytes = 1;
        while (value >= 0x80)
        {
            value >>= 7;
            bytes++;
        }

        return bytes;
    }

    /// <summary>
    /// Stages presence, component values and removals that differ from what was sent or are not confirmed. True if a value is above
    /// the size limit of the wire.
    /// </summary>
    private bool StageRecords(Entity e, EntityState? state, bool isOwner, long id)
    {
        bool tooLarge = false;
        if (state is null || !state.PresenceConfirmed)
        {
            bool repeat = state is not null && state.PresenceSince != 0 && id - state.LastSent <= _delay + 1;
            AddPart(-1, 0, ReadOnlySpan<byte>.Empty, repeat, 0);
        }

        for (int i = 0; i < _replicated.Length; i++)
        {
            int ci = _replicated[i];
            IComponentCodec codec = _registry[ci];
            EntityState.Component sent = state is null ? default : state.Components[i];
            bool visible = (codec.Flags & ComponentCodecFlags.OwnerOnly) == 0 || isOwner;
            bool recent = sent.LastSent != 0 && id - sent.LastSent <= _delay + 1;
            if (!visible || !codec.Has(_world, e))
            {
                if (!sent.Known) continue;
                bool removing = sent.Length == EntityState.Removed;
                AddPart(i, ReplicationWire.RemovedVersion, ReadOnlySpan<byte>.Empty, removing && recent, sent.LastSent);
                continue;
            }

            _valueWriter.Reset();
            codec.Write(_world, e, _valueWriter);
            ReadOnlySpan<byte> bytes = _valueWriter.WrittenSpan;
            bool differs = sent.Differs(codec.Version, bytes.Length, bytes);
            if (!differs && sent.Confirmed) continue;
            tooLarge |= bytes.Length > ReplicationWire.MaxComponentBytes;
            AddPart(i, codec.Version, bytes, !differs && recent, sent.LastSent);
        }

        return tooLarge;
    }

    private void AddPart(int slot, ushort version, ReadOnlySpan<byte> value, bool repeat, long lastSent)
    {
        int offset = _staged.Length;
        _staged.WriteU8(slot < 0 ? ReplicationWire.PresenceCodec : (byte)_replicated[slot]);
        _staged.WriteU16(version);
        _staged.WriteBlob(value);
        if (_partCount == _parts.Length) Array.Resize(ref _parts, _partCount * 2);
        _parts[_partCount++] = new Part
        {
            Offset = offset,
            Length = _staged.Length - offset,
            Slot = slot,
            Version = version,
            ValueLength = value.Length,
            Repeat = repeat,
            LastSent = lastSent,
        };
    }

    private void ReportOversized(uint nid, int bytes)
    {
        ref int reported = ref _oversized.GetValueRefOrAddDefault(nid, out bool existed);
        if (existed) return;
        reported = bytes;
        _unreported.Add(nid);
        OversizedEntities++;
    }

    /// <summary>
    /// Puts what of a candidate fits into the packet. False if something of it stays behind.
    /// </summary>
    private bool Emit(ClientView view, int c, long id, int budget)
    {
        ref Unit unit = ref _units[c];
        if (unit.Count == 0) return !unit.Dropped;
        int room = budget - _body.Length;
        if (_records == ReplicationWire.MaxEntitiesPerPacket || (unit.Divisible ? unit.Smallest : unit.Length) > room) return false;

        uint nid = _candIds[c];
        Span<Part> parts = _parts.AsSpan(unit.First, unit.Count);
        int length = VarBytes(nid) + 2;
        int chosen = 0;
        ulong components = 0;
        int firstValue = parts[0].Slot < 0 ? 1 : 0;
        for (int i = 0; i < parts.Length; i++)
        {
            ref Part part = ref parts[i];
            part.Chosen = unit.Length <= room || length + part.Length <= room;
            if (!part.Chosen) continue;
            length += part.Length;
            chosen++;
            if (part.Slot >= 0) components |= 1UL << part.Slot;
        }

        _body.WriteVarU32(nid);
        _body.WriteU8(ReplicationWire.OpUpsert);
        _body.WriteVarU32((uint)chosen);
        EntityState state = view.StateOf(nid) ?? view.Add(nid, _replicated.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Chosen) Send(state, parts[i], id);
        }

        state.LastSent = id;
        view.Note(id, nid, components);
        _records++;

        // The priority grows on while the longest waiting part stays behind.
        if (parts.Length <= firstValue || parts[firstValue].Chosen)
        {
            view.Priority[nid] = 0;
            view.Blocked.Remove(nid);
        }

        bool whole = chosen == parts.Length;
        unit = default;
        return whole;
    }

    /// <summary>Puts one record into the packet and takes it as sent.</summary>
    private void Send(EntityState state, in Part part, long id)
    {
        ReadOnlySpan<byte> record = _staged.WrittenSpan.Slice(part.Offset, part.Length);
        _body.WriteBytes(record);
        if (part.Slot < 0)
        {
            if (state.PresenceSince == 0) state.PresenceSince = id;
            return;
        }

        ref EntityState.Component c = ref state.Components[part.Slot];
        c.LastSent = id;
        ReadOnlySpan<byte> value = record[^part.ValueLength..];
        int length = part.Version == ReplicationWire.RemovedVersion ? EntityState.Removed : value.Length;
        if (!c.Differs(part.Version, length, value)) return;
        if (value.Length > 0 && (c.Value is null || c.Value.Length < value.Length)) c.Value = new byte[value.Length];
        value.CopyTo(c.Value);
        c.Known = true;
        c.Confirmed = false;
        c.Version = part.Version;
        c.Length = length;
        c.Since = id;
    }

    /// <summary>
    /// Writes the despawns that are due, or with <paramref name="repeats"/> those that are probably still on their way.
    /// </summary>
    private void EmitDespawns(ClientView view, long id, int budget, bool repeats)
    {
        for (int i = 0; i < view.Leaving.Count && _records < ReplicationWire.MaxEntitiesPerPacket; i++)
        {
            EntityState state = view.Leaving[i];
            // LastSent is this snapshot for one that the first pass wrote.
            if (state.LastSent == id || (state.LastSent != 0 && id - state.LastSent <= _delay + 1) != repeats) continue;
            if (_body.Length + VarBytes(state.NetId) + 1 > budget) break;
            _body.WriteVarU32(state.NetId);
            _body.WriteU8(ReplicationWire.OpDespawn);
            if (state.DespawnSince == 0) state.DespawnSince = id;
            state.LastSent = id;
            view.Note(id, state.NetId, 0);
            _records++;
        }
    }
}
