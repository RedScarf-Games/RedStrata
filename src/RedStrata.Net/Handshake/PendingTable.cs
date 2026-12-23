using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;

namespace RedStrata.Net.Handshake;

/// <summary>Identifies a half-open server handshake: source address plus client random.</summary>
internal readonly record struct PendingKey(NetAddress Address, ulong R0, ulong R1, ulong R2, ulong R3);

/// <summary>Source group used for subnet quotas: IPv4 /24, IPv6 /64, or one simulated host.</summary>
internal readonly record struct SubnetKey(byte Family, ulong Prefix)
{
    /// <summary>Returns the subnet group that <paramref name="address"/> belongs to.</summary>
    public static SubnetKey Of(NetAddress address)
    {
        if (!address.IsIp)
        {
            return new SubnetKey(0, address.SimHost);
        }

        Span<byte> bytes = stackalloc byte[16];
        address.EndPoint!.Address.TryWriteBytes(bytes, out int written);
        int take = written == 4 ? 3 : 8;
        ulong prefix = 0;
        for (int i = 0; i < take; i++)
        {
            prefix = (prefix << 8) | bytes[i];
        }

        return new SubnetKey(written == 4 ? (byte)4 : (byte)6, prefix);
    }
}

/// <summary>Lifecycle of a server handshake. Accepted and Rejected are terminal.</summary>
internal enum PendingState : byte
{
    /// <summary>Waiting for ClientFinish.</summary>
    Pending = 0,

    /// <summary>ServerAccept has been sealed; no reject may follow.</summary>
    Accepted = 1,

    /// <summary>SealedReject has been sealed; no accept may follow.</summary>
    Rejected = 2,
}

/// <summary>State kept for one half-open or completed server handshake.</summary>
internal sealed class PendingEntry
{
    public PendingEntry(HandshakeKeys keys, byte[] transcript2, byte[] serverHello, byte[] clientPublicKey, long createdMs)
    {
        Keys = keys;
        Transcript2 = transcript2;
        ServerHello = serverHello;
        ClientPublicKey = clientPublicKey;
        CreatedMs = createdMs;
    }

    public HandshakeKeys Keys { get; }
    public byte[] Transcript2 { get; }
    public byte[] ServerHello { get; }
    public byte[] ClientPublicKey { get; }
    public long CreatedMs { get; }
    public long Seq { get; set; }
    public PendingState State { get; private set; }

    /// <summary>Cached terminal datagram, resent verbatim to retransmitted ClientFinish messages.</summary>
    public byte[]? Reply { get; set; }

    /// <summary>True once the entry has left <see cref="PendingState.Pending"/>. Setting true accepts the entry.</summary>
    public bool Done
    {
        get => State != PendingState.Pending;
        set
        {
            if (value)
            {
                Accept();
            }
        }
    }

    /// <summary>Moves a pending entry to Accepted. Has no effect once terminal.</summary>
    public void Accept()
    {
        if (State == PendingState.Pending)
        {
            State = PendingState.Accepted;
        }
    }

    /// <summary>Moves a pending entry to Rejected and caches the reject datagram. Has no effect once terminal.</summary>
    public void Reject(byte[] reply)
    {
        if (State != PendingState.Pending)
        {
            return;
        }

        Reply = reply;
        State = PendingState.Rejected;
    }

    /// <summary>Zeroes secret material held by this entry.</summary>
    public void Clear()
    {
        Keys.Clear();
        CryptographicOperations.ZeroMemory(Transcript2);
    }
}

/// <summary>
/// Bounded table of server handshakes with time-based expiry. Quotas bound how much of the table one
/// address or subnet can occupy; when the table is full the most-loaded subnet's most-loaded address loses its oldest entry.
/// </summary>
internal sealed class PendingTable
{
    /// <summary>Maximum half-open handshakes held for one source address.</summary>
    public const int AddressQuota = 4;

    /// <summary>Maximum half-open handshakes held for one subnet (IPv4 /24, IPv6 /64, or a simulated host).</summary>
    public const int SubnetQuota = 32;

    private readonly Dictionary<PendingKey, PendingEntry> _entries = new();
    private readonly Dictionary<NetAddress, int> _perAddress = new();
    private readonly Dictionary<SubnetKey, int> _perSubnet = new();
    private readonly Queue<(PendingKey Key, long Seq)> _order = new();
    private long _nextSeq;

    public int Count => _entries.Count;

    public PendingEntry? Get(PendingKey key) => _entries.TryGetValue(key, out PendingEntry? entry) ? entry : null;

    /// <summary>Inserts an entry, enforcing per-address, per-subnet and total limits.</summary>
    public void Add(PendingKey key, PendingEntry entry, int limit)
    {
        Remove(key);
        NetAddress address = key.Address;
        SubnetKey subnet = SubnetKey.Of(address);

        while (CountOf(_perAddress, address) >= AddressQuota && RemoveOldest(address, subnet, bySubnet: false))
        {
        }

        while (CountOf(_perSubnet, subnet) >= SubnetQuota && RemoveOldest(address, subnet, bySubnet: true))
        {
        }

        while (_entries.Count >= limit && EvictForGlobal())
        {
        }

        entry.Seq = ++_nextSeq;
        _entries[key] = entry;
        Increment(_perAddress, address);
        Increment(_perSubnet, subnet);
        _order.Enqueue((key, entry.Seq));
        if (_order.Count > limit * 4)
        {
            Compact();
        }
    }

    /// <summary>Removes and clears one entry.</summary>
    public void Remove(PendingKey key)
    {
        if (_entries.Remove(key, out PendingEntry? entry))
        {
            Decrement(_perAddress, key.Address);
            Decrement(_perSubnet, SubnetKey.Of(key.Address));
            entry.Clear();
        }
    }

    /// <summary>Removes every entry created at or before <paramref name="nowMs"/> minus <paramref name="timeoutMs"/>.</summary>
    public void Expire(long nowMs, int timeoutMs)
    {
        while (_order.Count > 0)
        {
            (PendingKey key, long seq) = _order.Peek();
            if (!IsCurrent(key, seq, out PendingEntry? entry))
            {
                _order.Dequeue();
                continue;
            }

            if (nowMs - entry!.CreatedMs < timeoutMs)
            {
                break;
            }

            _order.Dequeue();
            Remove(key);
        }
    }

    /// <summary>Evicts the oldest entry of the most-loaded address inside the most-loaded subnet.</summary>
    private bool EvictForGlobal()
    {
        SubnetKey worstSubnet = default;
        int worstSubnetCount = 0;
        foreach (KeyValuePair<SubnetKey, int> pair in _perSubnet)
        {
            if (pair.Value > worstSubnetCount)
            {
                worstSubnetCount = pair.Value;
                worstSubnet = pair.Key;
            }
        }

        if (worstSubnetCount == 0)
        {
            return false;
        }

        NetAddress worstAddress = default;
        int worstAddressCount = 0;
        foreach (PendingKey key in _entries.Keys)
        {
            if (SubnetKey.Of(key.Address) != worstSubnet)
            {
                continue;
            }

            int count = _perAddress[key.Address];
            if (count > worstAddressCount)
            {
                worstAddressCount = count;
                worstAddress = key.Address;
            }
        }

        return worstAddressCount > 0 && RemoveOldest(worstAddress, worstSubnet, bySubnet: false);
    }

    /// <summary>Removes the oldest entry for an address, or for any address in a subnet when <paramref name="bySubnet"/> is set.</summary>
    private bool RemoveOldest(NetAddress address, SubnetKey subnet, bool bySubnet)
    {
        PendingKey victim = default;
        long oldest = long.MaxValue;
        bool found = false;
        foreach (KeyValuePair<PendingKey, PendingEntry> pair in _entries)
        {
            bool match = bySubnet
                ? SubnetKey.Of(pair.Key.Address) == subnet
                : pair.Key.Address == address;
            if (match && pair.Value.Seq < oldest)
            {
                oldest = pair.Value.Seq;
                victim = pair.Key;
                found = true;
            }
        }

        if (!found)
        {
            return false;
        }

        Remove(victim);
        return true;
    }

    private bool IsCurrent(PendingKey key, long seq, out PendingEntry? entry)
    {
        if (_entries.TryGetValue(key, out entry) && entry.Seq == seq)
        {
            return true;
        }

        entry = null;
        return false;
    }

    private void Compact()
    {
        var live = new Queue<(PendingKey Key, long Seq)>(_entries.Count);
        foreach ((PendingKey key, long seq) in _order)
        {
            if (IsCurrent(key, seq, out _))
            {
                live.Enqueue((key, seq));
            }
        }

        _order.Clear();
        foreach (var item in live)
        {
            _order.Enqueue(item);
        }
    }

    private static int CountOf<TKey>(Dictionary<TKey, int> counts, TKey key) where TKey : notnull =>
        counts.TryGetValue(key, out int count) ? count : 0;

    private static void Increment<TKey>(Dictionary<TKey, int> counts, TKey key) where TKey : notnull =>
        counts[key] = CountOf(counts, key) + 1;

    private static void Decrement<TKey>(Dictionary<TKey, int> counts, TKey key) where TKey : notnull
    {
        int count = CountOf(counts, key) - 1;
        if (count > 0)
        {
            counts[key] = count;
        }
        else
        {
            counts.Remove(key);
        }
    }
}
