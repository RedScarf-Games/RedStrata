using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.Replication;

/// <summary>
/// Per-client replication state: interest centre, owned entity, what was sent and confirmed of each entity, and priority
/// accumulators. One instance per connected client.
/// </summary>
public sealed class ClientView
{
    /// <summary>Limit of despawns that wait for confirmation. A client that reaches it is <see cref="Unresponsive"/>.</summary>
    public const int MaxPendingDespawns = 4096;

    /// <summary>Net ids of the entity records of one snapshot.</summary>
    private struct Sent
    {
        public long Id;
        public int Count;
        public uint[] NetIds;

        /// <summary>The components of each record, see <see cref="EntityState.Confirm"/>.</summary>
        public ulong[] Components;
    }

    private readonly Sent[] _sent = new Sent[ReplicationWire.SentHistory];
    private readonly LongMap<EntityState> _states = new(64);
    private readonly List<EntityState> _present = new(64);
    private readonly Stack<EntityState> _free = new(16);

    internal LongMap<int> Priority = new(64);
    internal long NextSnapshotId = 1;

    /// <summary>
    /// Net id to the first snapshot in which the entity had something to send and no place beside the own entity, until it gets one.
    /// </summary>
    internal readonly LongMap<long> Blocked = new(8);

    /// <summary>Last snapshot in which a blocked entity went first and the own one did not all fit, 0 for none.</summary>
    internal long LastWithoutOwn;

    /// <summary>Entities whose despawn is not confirmed, oldest first.</summary>
    internal readonly List<EntityState> Leaving = new(16);

    public ClientView()
    {
        for (int i = 0; i < _sent.Length; i++)
        {
            _sent[i].NetIds = new uint[16];
            _sent[i].Components = new ulong[16];
        }
    }

    /// <summary>Client interest centre in world metres. Set each tick by the host.</summary>
    public Double3 Position { get; set; }

    /// <summary>NetId of the entity this client owns, or 0 for none. Owner-only components go to this entity only.</summary>
    public uint OwnerNetId { get; set; }

    /// <summary>
    /// Number of the last input of this client whose effect the own entity shows, 0 for none. It goes with the snapshot, so a
    /// client that predicts knows which inputs to apply again. The host sets it before each build. The client takes it, and
    /// <see cref="InputsWaiting"/>, only from a snapshot that holds all of the own entity that is not confirmed.
    /// </summary>
    public ulong LastInput { get; set; }

    /// <summary>
    /// How many inputs wait after <see cref="LastInput"/>, null while none is used. It goes with the snapshot, so the client can set
    /// its pace. See <see cref="Session.InputQueue.Waiting"/>.
    /// </summary>
    public int? InputsWaiting { get; set; }

    /// <summary>
    /// Intents of this client that the host has taken. It goes with the snapshot, so the client knows how many still wait. See
    /// <see cref="Session.ServerSession.IntentsTaken"/>.
    /// </summary>
    public ulong IntentsTaken { get; set; }

    /// <summary>Highest snapshot id the client acknowledged; 0 when none.</summary>
    public long LastAcknowledged { get; private set; }

    /// <summary>
    /// True once <see cref="MaxPendingDespawns"/> despawns waited for confirmation. No further packets are built for
    /// this view: the host disconnects the client.
    /// </summary>
    public bool Unresponsive { get; private set; }

    /// <summary>Snapshots that were on their way when the newest acknowledgement arrived.</summary>
    internal long AckDelay { get; private set; }

    /// <summary>
    /// Records that the client applied snapshot <paramref name="id"/> and those of the 32 before it whose bit is set in
    /// <paramref name="earlier"/> (bit i = <c>id - 1 - i</c>). Ids that were never sent are ignored; repeated and old ones do
    /// no harm. A snapshot older than the last 256 confirms nothing.
    /// </summary>
    public void Acknowledge(long id, uint earlier = 0)
    {
        if (Unresponsive || id <= 0 || id >= NextSnapshotId) return;
        if (id > LastAcknowledged)
        {
            LastAcknowledged = id;
            AckDelay = NextSnapshotId - 1 - id;
        }

        bool gone = Confirm(id);
        for (long before = id - 1; earlier != 0 && before > 0; before--, earlier >>= 1)
        {
            if ((earlier & 1) != 0) gone |= Confirm(before);
        }

        if (gone) Compact();
    }

    private bool Confirm(long id)
    {
        ref Sent sent = ref _sent[id % ReplicationWire.SentHistory];
        if (sent.Id != id) return false;
        bool gone = false;
        for (int i = 0; i < sent.Count; i++)
        {
            if (!_states.TryGetValue(sent.NetIds[i], out EntityState state)) continue;
            state.Confirm(id, sent.Components[i]);
            if (!state.Gone) continue;
            _states.Remove(state.NetId);
            gone = true;
        }

        sent.Id = 0;
        return gone;
    }

    internal EntityState? StateOf(uint netId) => _states.TryGetValue(netId, out EntityState state) ? state : null;

    /// <summary>Makes the state of an entity whose first unit goes into a packet.</summary>
    internal EntityState Add(uint netId, int components)
    {
        if (!_free.TryPop(out EntityState? state)) state = new EntityState { Components = new EntityState.Component[components] };
        state.Reset(netId);
        _states[netId] = state;
        _present.Add(state);
        return state;
    }

    /// <summary>Turns the states of entities that are no candidates into pending despawns, and back those that returned.</summary>
    internal void Follow(ReadOnlySpan<uint> candidates, LongMap<int> candidateSet)
    {
        bool returned = false;
        for (int i = 0; i < candidates.Length && Leaving.Count > 0; i++)
        {
            if (StateOf(candidates[i]) is not { Leaving: true } state) continue;
            state.Return();
            _present.Add(state);
            returned = true;
        }

        if (returned) Compact();

        int kept = 0;
        for (int i = 0; i < _present.Count; i++)
        {
            EntityState state = _present[i];
            if (candidateSet.ContainsKey(state.NetId))
            {
                _present[kept++] = state;
                continue;
            }

            state.Leave();
            Leaving.Add(state);
        }

        _present.RemoveRange(kept, _present.Count - kept);
        if (Leaving.Count < MaxPendingDespawns) return;
        Unresponsive = true;
        _states.Clear();
        _present.Clear();
        Leaving.Clear();
        _free.Clear();
        Blocked.Clear();
    }

    private void Compact()
    {
        int kept = 0;
        for (int i = 0; i < Leaving.Count; i++)
        {
            EntityState state = Leaving[i];
            if (state.Gone) _free.Push(state);
            else if (state.Leaving) Leaving[kept++] = state;
        }

        Leaving.RemoveRange(kept, Leaving.Count - kept);
    }

    /// <summary>Starts the list of entities of the next snapshot.</summary>
    internal void Open(long id)
    {
        ref Sent sent = ref _sent[id % ReplicationWire.SentHistory];
        sent.Id = id;
        sent.Count = 0;
    }

    internal void Note(long id, uint netId, ulong components)
    {
        ref Sent sent = ref _sent[id % ReplicationWire.SentHistory];
        if (sent.Count == sent.NetIds.Length)
        {
            Array.Resize(ref sent.NetIds, sent.Count * 2);
            Array.Resize(ref sent.Components, sent.Count * 2);
        }

        sent.Components[sent.Count] = components;
        sent.NetIds[sent.Count++] = netId;
    }
}
