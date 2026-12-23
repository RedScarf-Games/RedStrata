using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using RedStrata.Net;
using RedStrata.Net.Discovery;
using RedStrata.Net.Tests.Support;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>Server and client behaviour: loss, loopback, real UDP, discovery and allocation.</summary>
public sealed class ServerClientTests2
{
    private static ScRig SimRig(out SimulatedNetwork net, SimulatedNetworkOptions? opt = null)
    {
        net = new SimulatedNetwork(opt);
        ushort port = 4000;
        SimulatedNetwork n = net;
        return new ScRig(n, () => n.Advance(1), n.CreateEndpoint(2, 7000), NetAddress.Sim(2, 7000),
            () => n.CreateEndpoint(1, port++));
    }

    /// <summary>Reliable-ordered delivery of 500 messages each way at 20% loss.</summary>
    [Test]
    public void ServerClientLossyReliableOrdered()
    {
        using ScRig rig = SimRig(out _, new SimulatedNetworkOptions { Loss = 0.2, Seed = 7 });
        NetClient client = rig.AddClient();
        Assert.True(client.Connect(), "connect starts");
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected, 20000), "connects under loss");
        ConnectionId conn = ScRig.FirstConnected(rig.DrainServer());
        Assert.True(conn.IsValid, "server connection id");

        const int N = 500;
        uint sendC = 0, sendS = 0;
        var gotS = new List<uint>(N);
        var gotC = new List<uint>(N);
        byte[] buf = new byte[4];
        for (int t = 0; t < 200000 && (gotS.Count < N || gotC.Count < N); t++)
        {
            if (sendC < N)
            {
                BinaryPrimitives.WriteUInt32BigEndian(buf, sendC);
                if (client.Send(0, buf)) sendC++;
            }
            if (sendS < N)
            {
                BinaryPrimitives.WriteUInt32BigEndian(buf, sendS);
                if (rig.Server.Send(conn, 0, buf)) sendS++;
            }
            rig.Step(1);
            foreach (Ev e in rig.DrainServer())
                if (e.Type == NetEventType.Message) gotS.Add(BinaryPrimitives.ReadUInt32BigEndian(e.Data));
            foreach (Ev e in ScRig.DrainClient(client))
                if (e.Type == NetEventType.Message) gotC.Add(BinaryPrimitives.ReadUInt32BigEndian(e.Data));
        }
        Assert.Equal(N, gotS.Count);
        Assert.Equal(N, gotC.Count);
        for (int i = 0; i < N; i++)
        {
            Assert.Equal((uint)i, gotS[i]);
            Assert.Equal((uint)i, gotC[i]);
        }
    }

    /// <summary>Single-player connect over the in-process loopback pair.</summary>
    [Test]
    public void ServerClientLoopbackSinglePlayer()
    {
        var clock = new ManualClock();
        (IDatagramSocket a, IDatagramSocket b) = Loopback.CreatePair();
        using ScRig rig = new ScRig(clock, () => clock.Now++, a, a.LocalAddress, () => b, 4);
        NetClient client = rig.AddClient();
        Assert.True(client.Connect(), "connect starts");
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected, 2000), "loopback connects");
        ConnectionId conn = ScRig.FirstConnected(rig.DrainServer());
        Assert.True(client.Send(1, new byte[] { 5 }), "client send");
        rig.Step(10);
        bool got = false;
        foreach (Ev e in rig.DrainServer())
            if (e.Type == NetEventType.Message && e.Data.Length == 1 && e.Data[0] == 5) got = true;
        Assert.True(got, "server receives loopback message");
        Assert.True(rig.Server.Send(conn, 1, new byte[] { 6 }), "server send");
        rig.Step(10);
        got = false;
        foreach (Ev e in ScRig.DrainClient(client))
            if (e.Type == NetEventType.Message && e.Data.Length == 1 && e.Data[0] == 6) got = true;
        Assert.True(got, "client receives loopback message");
    }

    /// <summary>Real UDP on 127.0.0.1 with an ephemeral port: connect and 100 ordered messages.</summary>
    [Test]
    public void ServerClientUdpLoopbackConnect()
    {
        UdpDatagramSocket srv;
        try
        {
            srv = new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0));
        }
        catch (SocketException)
        {
            return; // Sockets unavailable on this host: skip.
        }
        var clients = new List<UdpDatagramSocket>();
        using (srv)
        using (ScRig rig = new ScRig(new WallClock(), () => Thread.Sleep(1), srv, srv.LocalAddress, () =>
        {
            var s = new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0));
            clients.Add(s);
            return s;
        }, 4))
        {
            try
            {
                NetClient client = rig.AddClient();
                Assert.True(client.Connect(), "udp connect starts");
                Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected, 30000), "udp connects");
                ConnectionId conn = ScRig.FirstConnected(rig.DrainServer());
                Assert.True(conn.IsValid, "udp connection id");

                var got = new List<uint>();
                byte[] buf = new byte[4];
                uint sent = 0;
                for (int t = 0; t < 30000 && got.Count < 100; t++)
                {
                    if (sent < 100)
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(buf, sent);
                        if (client.Send(0, buf)) sent++;
                    }
                    rig.Step(1);
                    foreach (Ev e in rig.DrainServer())
                        if (e.Type == NetEventType.Message) got.Add(BinaryPrimitives.ReadUInt32BigEndian(e.Data));
                }
                Assert.Equal(100, got.Count);
                for (int i = 0; i < 100; i++) Assert.Equal((uint)i, got[i]);
            }
            finally
            {
                foreach (UdpDatagramSocket s in clients) s.Dispose();
            }
        }
    }

    /// <summary>A discovery query on the shared game socket gets a response.</summary>
    [Test]
    public void ServerClientDiscoveryAnsweredOnGameSocket()
    {
        using ScRig rig = SimRig(out SimulatedNetwork net);
        using var responder = new LanDiscoveryResponder(null, net, HandshakeRig.ProtocolId, 1, 7000);
        rig.Server.Discovery = responder;
        IDatagramSocket probe = net.CreateEndpoint(3, 9000);
        byte[] q = new byte[128];
        int n = DiscoveryWire.EncodeQuery(q, HandshakeRig.ProtocolId, 1, 0x1234UL);
        Assert.True(probe.Send(q.AsSpan(0, n), NetAddress.Sim(2, 7000)), "probe sends query");
        rig.Step(20);
        byte[] reply = new byte[1500];
        int len = probe.Receive(reply, out _);
        Assert.True(len > 0, "discovery reply received");
        Assert.Equal(DiscoveryWire.ResponseType, reply[0]);
    }

    /// <summary>Steady-state ticks with two clients exchanging messages allocate nothing.</summary>
    [Test]
    public void ServerClientSteadyStateZeroAlloc()
    {
        using ScRig rig = SimRig(out _);
        NetClient c1 = rig.AddClient();
        NetClient c2 = rig.AddClient();
        c1.Connect();
        c2.Connect();
        Assert.True(rig.RunUntil(() => c1.State == NetClientState.Connected && c2.State == NetClientState.Connected
            && rig.Server.Connections == 2), "both connect");
        byte[] payload = new byte[16];
        using NoGcScope noGc = NoGcScope.Enter();
        for (int t = 0; t < 1000; t++) Tick(rig, c1, c2, payload); // warm-up

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int t = 0; t < 1000; t++) Tick(rig, c1, c2, payload);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }

    /// <summary>Single client over an in-process loopback pair allocates nothing in steady state.</summary>
    [Test]
    public void ServerClientLoopbackZeroAlloc()
    {
        var clock = new ManualClock();
        (IDatagramSocket a, IDatagramSocket b) = Loopback.CreatePair();
        using ScRig rig = new ScRig(clock, () => clock.Now++, a, a.LocalAddress, () => b, 4);
        NetClient c1 = rig.AddClient();
        c1.Connect();
        Assert.True(rig.RunUntil(() => c1.State == NetClientState.Connected, 2000), "connects");
        byte[] payload = new byte[16];
        using NoGcScope noGc = NoGcScope.Enter();
        for (int t = 0; t < 1000; t++) { c1.Send(0, payload); rig.Step(1); DrainAll(rig, c1); }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int t = 0; t < 1000; t++) { c1.Send(0, payload); rig.Step(1); DrainAll(rig, c1); }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }

    private static void DrainAll(ScRig rig, NetClient c1)
    {
        while (rig.Server.Poll(out _)) { }
        while (c1.Poll(out _)) { }
    }

    private static void Tick(ScRig rig, NetClient c1, NetClient c2, byte[] payload)
    {
        c1.Send(0, payload);
        c2.Send(0, payload);
        rig.Step(1);
        while (rig.Server.Poll(out _)) { }
        while (c1.Poll(out _)) { }
        while (c2.Poll(out _)) { }
    }
}
