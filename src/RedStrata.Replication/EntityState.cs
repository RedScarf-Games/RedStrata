using System;

namespace RedStrata.Replication;

/// <summary>
/// What one client has been sent of one entity and what it has confirmed. A state exists once a unit of the entity went into a
/// packet, until the client confirms its despawn.
/// </summary>
internal sealed class EntityState
{
    /// <summary><see cref="Component.Length"/> of a sent removal.</summary>
    public const int Removed = -1;

    /// <summary><see cref="Component.Length"/> when the client may hold any value or none. It differs from every value.</summary>
    public const int Unknown = -2;

    /// <summary>The value of one component that was sent last.</summary>
    internal struct Component
    {
        /// <summary>False when the client needs nothing: never sent, or its removal is confirmed.</summary>
        public bool Known;
        public bool Confirmed;
        public ushort Version;
        public int Length;

        /// <summary>Snapshot that sent this value first without another value in between, 0 for none.</summary>
        public long Since;

        /// <summary>Last snapshot that held this component, 0 for none.</summary>
        public long LastSent;
        public byte[]? Value;

        public readonly bool Differs(ushort version, int length, ReadOnlySpan<byte> bytes) =>
            !Known || Length != length || Version != version || (length > 0 && !bytes.SequenceEqual(Value.AsSpan(0, length)));
    }

    public uint NetId;

    /// <summary>One per replicated codec.</summary>
    public Component[] Components = [];

    public long PresenceSince;
    public bool PresenceConfirmed;

    /// <summary>The entity left the sight of the client, which has not confirmed the despawn.</summary>
    public bool Leaving;

    public long DespawnSince;

    /// <summary>The despawn is confirmed.</summary>
    public bool Gone;

    /// <summary>Last snapshot with a record of this entity, 0 for none since it left or returned.</summary>
    public long LastSent;

    public void Reset(uint netId)
    {
        NetId = netId;
        PresenceSince = 0;
        PresenceConfirmed = false;
        Leaving = false;
        Gone = false;
        DespawnSince = 0;
        LastSent = 0;
        for (int i = 0; i < Components.Length; i++)
        {
            Components[i] = new Component { Value = Components[i].Value };
        }
    }

    /// <summary>Stops the values from counting; only which components the client may hold stays.</summary>
    public void Leave()
    {
        Leaving = true;
        DespawnSince = 0;
        LastSent = 0;
    }

    /// <summary>
    /// The entity is back before the client confirmed the despawn, so the client may still hold it, or not. Everything goes again,
    /// with the presence record, and a removal for each component that it may hold and the entity lacks now. It is not new: what
    /// does not fit one packet goes in parts.
    /// </summary>
    public void Return()
    {
        Leaving = false;
        DespawnSince = 0;
        PresenceSince = 0;
        PresenceConfirmed = false;
        LastSent = 0;
        for (int i = 0; i < Components.Length; i++)
        {
            ref Component c = ref Components[i];
            if (!c.Known) continue;
            c.Length = Unknown;
            c.Since = 0;
            c.LastSent = 0;
            c.Confirmed = false;
        }
    }

    /// <summary>
    /// The client applied snapshot <paramref name="id"/>, which held this entity with the components of
    /// <paramref name="components"/> (bit = index of the replicated codec).
    /// </summary>
    public void Confirm(long id, ulong components)
    {
        if (Leaving)
        {
            if (DespawnSince != 0 && DespawnSince <= id) Gone = true;
            return;
        }

        if (PresenceSince != 0 && PresenceSince <= id) PresenceConfirmed = true;
        for (int i = 0; i < Components.Length; i++)
        {
            ref Component c = ref Components[i];
            if ((components & (1UL << i)) == 0 || !c.Known || c.Since == 0 || c.Since > id) continue;
            c.Confirmed = true;
            if (c.Length == Removed) c.Known = false;
        }
    }
}
