using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using RedStrata.Net;
using RedStrata.Testing;
namespace RedStrata.Net.Tests;

/// <summary>Real-UDP loopback: simultaneous graceful disconnects must each be reported and removed.</summary>
public sealed class ServerClientUdpDisconnectTests
{
    private static void RunUdpDisconnect(int clientCount)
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
        }, clientCount + 1))
        {
            try
            {
                var list = new List<NetClient>();
                for (int i = 0; i < clientCount; i++)
                {
                    NetClient c = rig.AddClient();
                    Assert.True(c.Connect(), "udp connect starts");
                    list.Add(c);
                }
                Assert.True(rig.RunUntil(() => list.TrueForAll(c => c.State == NetClientState.Connected), 30000), "all udp connect");
                rig.DrainServer();

                for (int i = 0; i < list.Count; i++) list[i].Disconnect(NetReason.Graceful);
                int disconnected = 0;
                for (int t = 0; t < 200 && disconnected < clientCount; t++)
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
            finally
            {
                foreach (UdpDatagramSocket s in clients) s.Dispose();
            }
        }
    }

    /// <summary>Two UDP clients disconnect in the same tick; both are reported.</summary>
    [Test]
    public void UdpTwoSimultaneousDisconnectsBothReported()
    {
        RunUdpDisconnect(2);
    }

    /// <summary>Three UDP clients disconnect in the same tick; all are reported.</summary>
    [Test]
    public void UdpThreeSimultaneousDisconnectsAllReported()
    {
        RunUdpDisconnect(3);
    }
}
