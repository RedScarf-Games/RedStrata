using System;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Net.Discovery;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;
using RedStrata.Net.Tests.Support;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>Regression tests for the networking security hardening pass.</summary>
public sealed class NetHardeningTests
{
    private static ScRig SimRig(out SimulatedNetwork net)
    {
        net = new SimulatedNetwork();
        ushort port = 4000;
        SimulatedNetwork n = net;
        return new ScRig(n, () => n.Advance(1), n.CreateEndpoint(2, 7000), NetAddress.Sim(2, 7000),
            () => n.CreateEndpoint(1, port++));
    }

    private static byte[] CookieDatagram()
    {
        byte[] d = new byte[HandshakeWire.CookieReplySize];
        d[0] = HandshakeWire.TypeCookie;
        d[1] = HandshakeWire.Version;
        d[2] = (byte)HandshakeWire.CookieSize;
        return d;
    }

    /// <summary>A Cookie is only accepted while the client is in HelloSent.</summary>
    [Test]
    public void NetHardeningCookieRejectedBeforeHello()
    {
        using var rig = new HandshakeRig();
        var cap = new CaptureOutput();
        HandshakeResult r = rig.Client.Process(HandshakeRig.ServerAddress, CookieDatagram(), 0, cap);
        Assert.True(r.Status == HandshakeStatus.Pending, "idle client must ignore cookie");
        Assert.Equal(0, cap.Sent.Count);

        // Positive control: after Start the same cookie is answered.
        rig.Start();
        var cap2 = new CaptureOutput();
        rig.Client.Process(HandshakeRig.ServerAddress, CookieDatagram(), 0, cap2);
        Assert.True(cap2.Sent.Count == 1, "cookie in HelloSent should produce ClientHelloCookie");
    }

    /// <summary>A plain unauthenticated Reject is only a hint; the handshake fails at timeout with the recorded reason.</summary>
    [Test]
    public void NetHardeningPlainRejectIsHintUntilTimeout()
    {
        using var rig = new HandshakeRig();
        rig.Start();
        var cap = new CaptureOutput();
        byte[] reject = new byte[HandshakeWire.RejectSize];
        HandshakeWire.WriteReject(reject, (byte)NetReason.Rejected);

        HandshakeResult r = rig.Client.Process(HandshakeRig.ServerAddress, reject, 0, cap);
        Assert.True(r.Status == HandshakeStatus.Pending, "plain reject must not fail immediately");

        r = rig.Client.Update(1000, cap);
        Assert.True(r.Status == HandshakeStatus.Pending, "still pending before timeout");

        r = rig.Client.Update(6000, cap);
        Assert.True(r.Status == HandshakeStatus.Failed, "should fail after timeout");
        Assert.True(r.Reason == NetReason.Rejected, "should report recorded reason");
    }

    /// <summary>Pinned trust compares fingerprints exactly; a single flipped byte is untrusted.</summary>
    [Test]
    public void NetHardeningPinnedTrustFingerprint()
    {
        var crypto = BclCryptoProvider.Instance;
        byte[] key = new byte[64];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i * 7 + 3);
        byte[] fp = PinnedTrustStore.Fingerprint(crypto, key);
        var store = new PinnedTrustStore(crypto, NetAddress.Sim(2, 7000), fp);
        Assert.True(store.IsTrusted(NetAddress.Sim(2, 7000), key), "matching key must be trusted");

        byte[] altered = (byte[])key.Clone();
        altered[10] ^= 0x01;
        Assert.False(store.IsTrusted(NetAddress.Sim(2, 7000), altered), "altered key must not be trusted");
    }

    /// <summary>TOFU compares remembered keys exactly.</summary>
    [Test]
    public void NetHardeningTofuTrustCompare()
    {
        byte[] key = new byte[64];
        for (int i = 0; i < key.Length; i++) key[i] = (byte)(i ^ 0x5A);
        var store = new TofuTrustStore();
        store.Remember(NetAddress.Sim(2, 7000), key);
        Assert.True(store.IsTrusted(NetAddress.Sim(2, 7000), key), "remembered key must be trusted");

        byte[] altered = (byte[])key.Clone();
        altered[63] ^= 0x80;
        Assert.False(store.IsTrusted(NetAddress.Sim(2, 7000), altered), "altered key must not be trusted");
    }

    /// <summary>The event queue saturates at its configured caps and refuses unbounded growth.</summary>
    [Test]
    public void NetHardeningEventQueueBounded()
    {
        var q = new EventQueue(maxEvents: 10, maxArenaBytes: 1024);
        Assert.False(q.IsSaturated, "empty queue is not saturated");

        q.BeginBatch();
        q.Store(new byte[1024]);
        Assert.True(q.IsSaturated, "arena at cap must saturate");

        var q2 = new EventQueue(maxEvents: 10, maxArenaBytes: 1 << 20);
        q2.BeginBatch();
        for (int i = 0; i < 10; i++) q2.Enqueue(new NetEvent(NetEventType.Message, new ConnectionId(1), 0, NetReason.None, ReadOnlyMemory<byte>.Empty));
        Assert.Equal(10, q2.Count);
        Assert.True(q2.IsSaturated, "event count at cap must saturate");

        bool threw = false;
        try
        {
            for (int i = 0; i < 10 * 1000; i++)
                q2.Enqueue(new NetEvent(NetEventType.Message, new ConnectionId(1), 0, NetReason.None, ReadOnlyMemory<byte>.Empty));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Assert.True(threw, "enqueue past the hard limit must fail rather than grow");
        Assert.True(q2.Count <= 10 + EventQueue.EventSlack, "count must stay within hard limit");
    }

    /// <summary>The discovery response must not amplify more than 4x the query size.</summary>
    [Test]
    public void NetHardeningDiscoveryAmplificationRatio()
    {
        Assert.True(DiscoveryWire.MaxResponseSize <= 4 * DiscoveryWire.QueryPadTo,
            "MaxResponseSize must be at most 4x QueryPadTo");
    }

    /// <summary>Discovery answers are globally rate limited even across many distinct sources.</summary>
    [Test]
    public void NetHardeningDiscoveryGlobalCap()
    {
        var clock = new ManualClock();
        var responder = new LanDiscoveryResponder(null, clock, HandshakeRig.ProtocolId, 1, 7000);
        var reply = new CountingSocket();
        byte[] query = new byte[DiscoveryWire.QueryPadTo];
        for (int i = 0; i < 200; i++)
        {
            int len = DiscoveryWire.EncodeQuery(query, HandshakeRig.ProtocolId, 1, (ulong)i + 1);
            responder.TryHandle(NetAddress.Sim(10, (ushort)(1000 + i)), query.AsSpan(0, len), reply);
        }
        Assert.True(reply.Sent > 0, "some discovery replies must be sent");
        Assert.True(reply.Sent <= 64, "global burst must cap replies");
        responder.Dispose();
    }

    /// <summary>Datagrams from an unrelated address must not disconnect or move an established client.</summary>
    [Test]
    public void NetHardeningSpoofedDatagramsDoNotAffectPeer()
    {
        using ScRig rig = SimRig(out SimulatedNetwork net);
        NetClient client = rig.AddClient();
        Assert.True(client.Connect(), "connect should start");
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected), "client should connect");
        rig.DrainServer();

        IDatagramSocket spoofer = net.CreateEndpoint(3, 9000);
        byte[] junk = new byte[64];
        for (int i = 0; i < 500; i++)
        {
            junk[0] = (byte)i;
            junk[1] = (byte)(i >> 8);
            spoofer.Send(junk, NetAddress.Sim(1, 4000));
            spoofer.Send(junk, NetAddress.Sim(2, 7000));
            rig.Step(1);
        }
        rig.Step(20);

        Assert.True(client.State == NetClientState.Connected, "client must stay connected");
        Assert.Equal(1, rig.Server.Connections);
        Assert.True(client.Send(0, new byte[] { 1, 2, 3 }), "client send should succeed");
        Assert.True(rig.RunUntil(() => HasMessage(rig)), "message should still reach server");
        spoofer.Dispose();
    }

    private static bool HasMessage(ScRig rig)
    {
        foreach (Ev e in rig.DrainServer())
        {
            if (e.Type == NetEventType.Message) return true;
        }
        return false;
    }

    /// <summary>Malformed datagrams must never escape Update or Poll, and must not disconnect a live client.</summary>
    [Test]
    public void NetHardeningFuzzDoesNotThrow()
    {
        using ScRig rig = SimRig(out SimulatedNetwork net);
        NetClient client = rig.AddClient();
        Assert.True(client.Connect(), "connect should start");
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected), "client should connect");

        IDatagramSocket raw = net.CreateEndpoint(3, 9000);
        NetAddress target = NetAddress.Sim(2, 7000);
        byte[] buf = new byte[1500];
        ulong state = 0x0DDC0FFEE1234567UL;
        for (int i = 0; i < 100_000; i++)
        {
            ulong r = SplitMix64(ref state);
            int len = (int)(r % 1501);
            for (int b = 0; b < len; b += 8)
            {
                ulong w = SplitMix64(ref state);
                for (int k = 0; k < 8 && b + k < len; k++) buf[b + k] = (byte)(w >> (8 * k));
            }
            if (len > 0) buf[0] = (byte)i;
            raw.Send(buf.AsSpan(0, len), target);
            if (i % 50 == 49) rig.Step(1);
        }
        rig.Step(20);
        Assert.True(client.State == NetClientState.Connected, "client must stay connected after fuzzing");
        raw.Dispose();
    }

    private static ulong SplitMix64(ref ulong state)
    {
        ulong z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Socket that counts sends and never receives.</summary>
    private sealed class CountingSocket : IDatagramSocket
    {
        public int Sent { get; private set; }

        public NetAddress LocalAddress => NetAddress.Sim(9, 9999);

        public bool Send(ReadOnlySpan<byte> datagram, in NetAddress to)
        {
            Sent++;
            return true;
        }

        public int Receive(Span<byte> destination, out NetAddress from)
        {
            from = default;
            return -1;
        }

        public void Dispose()
        {
        }
    }
}
