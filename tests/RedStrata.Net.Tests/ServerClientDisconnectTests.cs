using System;
using System.Collections.Generic;
using RedStrata.Net;
using RedStrata.Testing;
namespace RedStrata.Net.Tests;

/// <summary>Simultaneous graceful disconnects must each reach the server as their own Disconnected event.</summary>
public sealed class ServerClientDisconnectTests
{
    private static ScRig SimRig(out SimulatedNetwork net)
    {
        net = new SimulatedNetwork(null);
        ushort port = 4100;
        var n = net;
        return new ScRig(n, () => n.Advance(1), n.CreateEndpoint(2, 7100), NetAddress.Sim(2, 7100),
            () => n.CreateEndpoint(1, port++));
    }

    private static void RunDisconnectScenario(int clientCount)
    {
        using ScRig rig = SimRig(out _);
        var clients = new List<NetClient>();
        for (int i = 0; i < clientCount; i++)
        {
            NetClient c = rig.AddClient();
            c.Connect();
            clients.Add(c);
        }
        Assert.True(rig.RunUntil(() => clients.TrueForAll(c => c.State == NetClientState.Connected)), "all connect");
        rig.DrainServer();

        for (int i = 0; i < clients.Count; i++) clients[i].Disconnect(NetReason.Graceful);
        int disconnected = 0;
        for (int t = 0; t < 5; t++)
        {
            rig.Step(1);
            foreach (Ev e in rig.DrainServer())
            {
                if (e.Type == NetEventType.Disconnected)
                {
                    Assert.Equal(NetReason.Graceful, e.Reason);
                    disconnected++;
                }
            }
        }
        Assert.Equal(clientCount, disconnected);
        Assert.Equal(0, rig.Server.Connections);
    }

    /// <summary>Two clients disconnect in the same tick; both are reported and removed.</summary>
    [Test]
    public void TwoSimultaneousDisconnectsBothReported()
    {
        RunDisconnectScenario(2);
    }

    /// <summary>Three clients disconnect in the same tick; all are reported and removed.</summary>
    [Test]
    public void ThreeSimultaneousDisconnectsAllReported()
    {
        RunDisconnectScenario(3);
    }
}
