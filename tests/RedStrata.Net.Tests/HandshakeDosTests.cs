using System;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>Handshake denial-of-service hardening: pending quotas, cookie-hello rate limit, and entry state machine.</summary>
public sealed class HandshakeDosTests
{
    private static PendingEntry NewEntry(long createdMs) =>
        new(new HandshakeKeys(), new byte[4], new byte[4], new byte[4], createdMs);

    private static PendingKey Key(NetAddress address, ulong random) =>
        new(address, random, 0, 0, 0);

    private static int CountFromHost(PendingTable table, uint host, int ports)
    {
        int n = 0;
        for (int port = 1; port <= ports; port++)
        {
            if (table.Get(Key(NetAddress.Sim(host, (ushort)port), 1)) is not null)
            {
                n++;
            }
        }
        return n;
    }

    /// <summary>One address cycling clientRandom must not evict a legitimate pending entry from another address.</summary>
    [Test]
    public void HandshakeDosAttackerCycleCannotEvictLegitimateEntry()
    {
        var table = new PendingTable();
        NetAddress legit = NetAddress.Sim(9, 4001);
        PendingKey legitKey = Key(legit, 777);
        table.Add(legitKey, NewEntry(0), 64);

        NetAddress attacker = NetAddress.Sim(3, 4002);
        for (ulong r = 1; r <= 500; r++)
        {
            table.Add(Key(attacker, r), NewEntry(0), 64);
        }

        Assert.True(table.Get(legitKey) is not null, "legitimate entry survived");
        Assert.True(table.Count <= 64, "global limit respected");
    }

    /// <summary>Entries from one subnet are capped by the subnet quota; another subnet is unaffected.</summary>
    [Test]
    public void HandshakeDosSubnetQuotaCapsOneSubnet()
    {
        var table = new PendingTable();
        NetAddress legit = NetAddress.Sim(9, 4001);
        PendingKey legitKey = Key(legit, 5);
        table.Add(legitKey, NewEntry(0), HandshakeWire.PendingLimit);

        for (int port = 1; port <= 60; port++)
        {
            table.Add(Key(NetAddress.Sim(5, (ushort)port), 1), NewEntry(0), HandshakeWire.PendingLimit);
        }

        int fromSubnet = CountFromHost(table, 5, 60);
        Assert.True(fromSubnet <= PendingTable.SubnetQuota, "subnet quota enforced");
        Assert.True(table.Get(legitKey) is not null, "other subnet entry survived");
    }

    /// <summary>Token bucket: a burst is allowed per address, excess is dropped, and another address still passes.</summary>
    [Test]
    public void HandshakeDosRateLimiterDropsExcessFromOneAddress()
    {
        var limiter = new HandshakeRateLimiter(burst: 4, refillMs: 250, maxSources: 16);
        NetAddress flooder = NetAddress.Sim(3, 4001);
        NetAddress honest = NetAddress.Sim(8, 4001);

        int allowed = 0;
        for (int i = 0; i < 10; i++)
        {
            if (limiter.TryAcquire(flooder, 1000)) allowed++;
        }
        Assert.Equal(4, allowed);
        Assert.True(limiter.TryAcquire(honest, 1000), "other address still allowed");
        Assert.True(limiter.TryAcquire(flooder, 1250), "flooder regains one token after refill");
        Assert.False(limiter.TryAcquire(flooder, 1250), "only one token regained");
    }

    /// <summary>After Accept, a later Reject cannot change the outcome; after Reject, Accept cannot either.</summary>
    [Test]
    public void HandshakeDosStateIsTerminalAndExclusive()
    {
        PendingEntry accepted = NewEntry(0);
        accepted.Accept();
        accepted.Reject(new byte[] { 1, 2, 3 });
        Assert.True(accepted.State == PendingState.Accepted, "accept stays terminal");
        Assert.True(accepted.Done, "accepted is done");
        Assert.True(accepted.Reply is null, "no reject reply after accept");

        PendingEntry rejected = NewEntry(0);
        rejected.Reject(new byte[] { 9 });
        rejected.Accept();
        Assert.True(rejected.State == PendingState.Rejected, "reject stays terminal");
        Assert.True(rejected.Done, "rejected is done");
        Assert.True(rejected.Reply is not null && rejected.Reply.Length == 1, "reject reply kept");
    }
}
