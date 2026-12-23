using System;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>Server and client end-to-end behaviour over the simulated network.</summary>
public sealed class ServerClientTests
{
    private static ScRig SimRig(out SimulatedNetwork net, int maxConnections = 64, Func<NetAddress, ReadOnlyMemory<byte>, NetReason>? admission = null,
        SimulatedNetworkOptions? opt = null)
    {
        net = new SimulatedNetwork(opt);
        ushort port = 4000;
        var n = net;
        return new ScRig(n, () => n.Advance(1), n.CreateEndpoint(2, 7000), NetAddress.Sim(2, 7000),
            () => n.CreateEndpoint(1, port++), maxConnections, admission);
    }

    /// <summary>Connect plus bidirectional messages on all four channel kinds.</summary>
    [Test]
    public void ServerClientConnectAndMessages()
    {
        using ScRig rig = SimRig(out SimulatedNetwork net);
        NetClient client = rig.AddClient();
        Assert.True(client.Connect(), "Connect should start");
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected), "client should connect");

        List<Ev> sEvents = rig.DrainServer();
        ConnectionId conn = ScRig.FirstConnected(sEvents);
        Assert.True(conn.IsValid, "server should report a valid connection");
        Assert.Equal(1, rig.Server.Connections);

        for (byte ch = 0; ch < 4; ch++)
            Assert.True(client.Send(ch, new byte[] { ch, 1, 2 }), "client send on channel " + ch);
        rig.Step(200);

        int received = 0;
        foreach (Ev e in rig.DrainServer())
        {
            if (e.Type != NetEventType.Message) continue;
            Assert.Equal(conn.Value, e.Conn.Value);
            Assert.Equal(3, e.Data.Length);
            Assert.Equal(e.Channel, e.Data[0]);
            received++;
        }
        Assert.Equal(4, received);

        for (byte ch = 0; ch < 4; ch++)
            Assert.True(rig.Server.Send(conn, ch, new byte[] { 9, ch }), "server send on channel " + ch);
        rig.Step(200);

        int back = 0;
        foreach (Ev e in ScRig.DrainClient(client))
        {
            if (e.Type != NetEventType.Message) continue;
            Assert.Equal(9, e.Data[0]);
            Assert.Equal(e.Channel, e.Data[1]);
            back++;
        }
        Assert.Equal(4, back);
        _ = net;
    }

    /// <summary>Four concurrent clients all receive one broadcast.</summary>
    [Test]
    public void ServerClientBroadcastToFourClients()
    {
        using ScRig rig = SimRig(out _);
        for (int i = 0; i < 4; i++) rig.AddClient();
        foreach (NetClient c in rig.Clients) c.Connect();
        Assert.True(rig.RunUntil(() => rig.Clients.TrueForAll(c => c.State == NetClientState.Connected)), "all connect");
        Assert.Equal(4, rig.Server.Connections);
        rig.DrainServer();

        int sent = rig.Server.Broadcast(0, new byte[] { 0x42, 0x43 });
        Assert.Equal(4, sent);
        rig.Step(200);

        foreach (NetClient c in rig.Clients)
        {
            int got = 0;
            foreach (Ev e in ScRig.DrainClient(c))
                if (e.Type == NetEventType.Message && e.Data.Length == 2 && e.Data[0] == 0x42) got++;
            Assert.Equal(1, got);
        }
    }

    /// <summary>A full server rejects the extra client with ServerFull or Rejected.</summary>
    [Test]
    public void ServerClientServerFullDisconnects()
    {
        using ScRig rig = SimRig(out _, maxConnections: 1);
        NetClient first = rig.AddClient();
        NetClient second = rig.AddClient();
        first.Connect();
        Assert.True(rig.RunUntil(() => first.State == NetClientState.Connected), "first connects");
        second.Connect();
        Assert.True(rig.RunUntil(() => second.State == NetClientState.Disconnected), "second is refused");
        Assert.True(second.Reason == NetReason.ServerFull || second.Reason == NetReason.Rejected,
            "unexpected reason " + second.Reason);
        Assert.Equal(1, rig.Server.Connections);
    }

    /// <summary>An admission hook's reject reason reaches the client.</summary>
    [Test]
    public void ServerClientAdmissionRejectPropagates()
    {
        using ScRig rig = SimRig(out _, admission: (a, p) => NetReason.Rejected);
        NetClient client = rig.AddClient();
        client.Connect();
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Disconnected), "client is refused");
        Assert.Equal(NetReason.Rejected, client.Reason);
        Assert.Equal(0, rig.Server.Connections);
    }

    /// <summary>A client pinned to the wrong server key fails with AuthFailed.</summary>
    [Test]
    public void ServerClientWrongPinnedKeyAuthFails()
    {
        using ScRig rig = SimRig(out _);
        byte[] wrong = new byte[32];
        wrong[0] = 0xAB;
        NetClient client = rig.AddClient(pin: wrong);
        client.Connect();
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Disconnected), "client fails");
        Assert.Equal(NetReason.AuthFailed, client.Reason);
        Assert.Equal(0, rig.Server.Connections);
    }

    /// <summary>A server-side kick reaches the client as Disconnected(Kicked).</summary>
    [Test]
    public void ServerClientKickReachesClient()
    {
        using ScRig rig = SimRig(out _);
        NetClient client = rig.AddClient();
        client.Connect();
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected), "connects");
        ConnectionId conn = ScRig.FirstConnected(rig.DrainServer());
        rig.Server.Disconnect(conn, NetReason.Kicked);
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Disconnected), "client sees kick");
        Assert.Equal(NetReason.Kicked, client.Reason);
        Assert.Equal(0, rig.Server.Connections);
    }

    /// <summary>A client times out when the server stops responding.</summary>
    [Test]
    public void ServerClientTimeoutWhenServerSilent()
    {
        using ScRig rig = SimRig(out _);
        NetClient client = rig.AddClient();
        client.Connect();
        Assert.True(rig.RunUntil(() => client.State == NetClientState.Connected), "connects");
        bool gone = false;
        for (int t = 0; t < 30000 && !gone; t++)
        {
            rig.StepClientsOnly(1);
            gone = client.State == NetClientState.Disconnected;
        }
        Assert.True(gone, "client should time out");
        Assert.Equal(NetReason.Timeout, client.Reason);
    }
}
