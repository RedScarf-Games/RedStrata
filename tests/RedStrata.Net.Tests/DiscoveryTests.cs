using System;
using RedStrata.Net;
using RedStrata.Net.Discovery;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>LAN discovery tests on SimulatedNetwork.</summary>
public sealed class DiscoveryTests
{
    private const ulong Proto = 0xABCDEF01UL;
    private const uint Ver = 3;

    private static void Pump(SimulatedNetwork net, int steps, Action<long> each)
    {
        for (int i = 0; i < steps; i++)
        {
            net.Advance(1);
            each(net.NowMs);
        }
    }

    private static LanDiscoveryResponder MakeResponder(SimulatedNetwork net, string name, ulong proto = Proto)
    {
        IDatagramSocket s = net.CreateEndpoint(DiscoveryWire.DefaultPort);
        var r = new LanDiscoveryResponder(s, net, proto, Ver, 7777);
        r.ServerName = name;
        r.MaxPlayers = 16;
        r.PlayerCount = 2;
        return r;
    }

    [Test]
    public void TwoServersFoundAndSortedByName()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions());
        LanDiscoveryResponder a = MakeResponder(net, "zeta");
        LanDiscoveryResponder b = MakeResponder(net, "alpha");
        var client = new LanDiscovery(net.CreateEndpoint(DiscoveryWire.DefaultPort), net,
            NetAddress.SimBroadcast(DiscoveryWire.DefaultPort), Proto, Ver);
        client.Start();
        Pump(net, 50, now => { a.Update(); b.Update(); client.Update(now); });
        Assert.Equal(2, client.Servers.Count);
        Assert.Equal("alpha", client.Servers[0].Name);
        Assert.Equal("zeta", client.Servers[1].Name);
        Assert.Equal(7777, client.Servers[0].Address.Port);
        Assert.Equal(16, client.Servers[0].MaxPlayers);
    }

    [Test]
    public void WrongProtocolIdIgnored()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions());
        LanDiscoveryResponder a = MakeResponder(net, "other", Proto + 1);
        var client = new LanDiscovery(net.CreateEndpoint(DiscoveryWire.DefaultPort), net,
            NetAddress.SimBroadcast(DiscoveryWire.DefaultPort), Proto, Ver);
        client.Start();
        Pump(net, 50, now => { a.Update(); client.Update(now); });
        Assert.Equal(0, client.Servers.Count);
    }

    [Test]
    public void ExpiresWhenResponderStops()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions());
        LanDiscoveryResponder a = MakeResponder(net, "gone");
        var opts = new LanDiscoveryOptions { QueryIntervalMs = 100, ExpiryMs = 300 };
        var client = new LanDiscovery(net.CreateEndpoint(DiscoveryWire.DefaultPort), net,
            NetAddress.SimBroadcast(DiscoveryWire.DefaultPort), Proto, Ver, opts);
        client.Start();
        Pump(net, 50, now => { a.Update(); client.Update(now); });
        Assert.Equal(1, client.Servers.Count);
        Pump(net, 500, now => client.Update(now));
        Assert.Equal(0, client.Servers.Count);
    }

    [Test]
    public void MalformedPacketsIgnored()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions());
        LanDiscoveryResponder a = MakeResponder(net, "ok");
        IDatagramSocket attacker = net.CreateEndpoint(DiscoveryWire.DefaultPort);
        var client = new LanDiscovery(net.CreateEndpoint(DiscoveryWire.DefaultPort), net,
            NetAddress.SimBroadcast(DiscoveryWire.DefaultPort), Proto, Ver);
        byte[] junk = new byte[1500];
        new Random(5).NextBytes(junk);
        client.Start();
        Pump(net, 5, now =>
        {
            attacker.Send(new byte[] { 0x40 }, NetAddress.SimBroadcast(DiscoveryWire.DefaultPort));
            attacker.Send(new byte[] { 0x41, 1, 2, 3 }, NetAddress.SimBroadcast(DiscoveryWire.DefaultPort));
            attacker.Send(junk, NetAddress.SimBroadcast(DiscoveryWire.DefaultPort));
            attacker.Send(junk.AsSpan(0, 40), NetAddress.SimBroadcast(DiscoveryWire.DefaultPort));
            a.Update();
            client.Update(now);
        });
        Pump(net, 50, now => { a.Update(); client.Update(now); });
        Assert.Equal(1, client.Servers.Count);
    }

    [Test]
    public void ResponseWithinFourTimesQuery()
    {
        byte[] q = new byte[DiscoveryWire.QueryPadTo];
        int qLen = DiscoveryWire.EncodeQuery(q, Proto, Ver, 42);
        byte[] r = new byte[DiscoveryWire.MaxResponseSize];
        string longName = new string('x', 200);
        byte[] app = new byte[1000];
        int rLen = DiscoveryWire.EncodeResponse(r, 42, Proto, Ver, 1, 1, 2, longName, app, new byte[32]);
        Assert.True(rLen <= DiscoveryWire.MaxResponseSize);
        Assert.True(rLen <= qLen * 4);
    }

    [Test]
    public void TryHandleReturnsFalseForNonDiscovery()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions());
        var r = new LanDiscoveryResponder(null, net, Proto, Ver, 7777);
        IDatagramSocket s = net.CreateEndpoint(DiscoveryWire.DefaultPort);
        byte[] game = { 0x10, 0, 0 };
        Assert.False(r.TryHandle(NetAddress.Sim(1, 1000), game, s));
        byte[] q = new byte[DiscoveryWire.QueryPadTo];
        int qLen = DiscoveryWire.EncodeQuery(q, Proto, Ver, 9);
        Assert.True(r.TryHandle(NetAddress.Sim(1, 1000), q.AsSpan(0, qLen), s));
    }

    [Test]
    public void RateLimitDropsFloodFromOneSource()
    {
        var net = new SimulatedNetwork(new SimulatedNetworkOptions());
        var r = new LanDiscoveryResponder(null, net, Proto, Ver, 7777);
        IDatagramSocket replier = net.CreateEndpoint(DiscoveryWire.DefaultPort);
        var from = NetAddress.Sim(9, 1000);
        IDatagramSocket sink = net.CreateEndpoint(9, 1000);
        byte[] q = new byte[DiscoveryWire.QueryPadTo];
        int qLen = DiscoveryWire.EncodeQuery(q, Proto, Ver, 1);
        for (int i = 0; i < 20; i++) r.TryHandle(from, q.AsSpan(0, qLen), replier);
        net.Advance(5);
        int replies = 0;
        Span<byte> buf = stackalloc byte[DiscoveryWire.MaxResponseSize];
        while (sink.Receive(buf, out _) >= 0) replies++;
        Assert.True(replies < 20);
        Assert.True(replies > 0);
    }

    [Test]
    public void SameAddressesAreDeterministic()
    {
        var net1 = new SimulatedNetwork(new SimulatedNetworkOptions());
        var net2 = new SimulatedNetwork(new SimulatedNetworkOptions());
        string first = RunScenario(net1);
        string second = RunScenario(net2);
        Assert.Equal(first, second);
    }

    private static string RunScenario(SimulatedNetwork net)
    {
        LanDiscoveryResponder a = MakeResponder(net, "b");
        LanDiscoveryResponder b = MakeResponder(net, "a");
        var client = new LanDiscovery(net.CreateEndpoint(DiscoveryWire.DefaultPort), net,
            NetAddress.SimBroadcast(DiscoveryWire.DefaultPort), Proto, Ver);
        client.Start();
        Pump(net, 50, now => { a.Update(); b.Update(); client.Update(now); });
        var sb = new System.Text.StringBuilder();
        foreach (DiscoveredServer s in client.Servers) sb.Append(s.Name).Append('|').Append(s.Address.ToString()).Append(';');
        return sb.ToString();
    }

    /// <summary>Wall-clock time source for the real-socket loopback test.</summary>
    private sealed class StopwatchClock : IClock
    {
        private readonly System.Diagnostics.Stopwatch _sw = System.Diagnostics.Stopwatch.StartNew();
        public long NowMs => _sw.ElapsedMilliseconds;
    }

    [Test]
    public void LoopbackUdpResponderFoundWithin2Seconds()
    {
        var clock = new StopwatchClock();
        using var serverSocket = new UdpDatagramSocket(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        ushort gamePort = (ushort)serverSocket.LocalAddress.EndPoint!.Port;
        var responder = new LanDiscoveryResponder(serverSocket, clock, Proto, Ver, gamePort);
        responder.ServerName = "loopback";
        responder.MaxPlayers = 8;
        responder.PlayerCount = 1;

        using var clientSocket = new UdpDatagramSocket(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var client = new LanDiscovery(clientSocket, clock,
            NetAddress.FromIp(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, gamePort)), Proto, Ver);
        client.Start();
        try
        {
            long deadline = clock.NowMs + 2000;
            while (client.Servers.Count == 0 && clock.NowMs < deadline)
            {
                responder.Update();
                client.Update(clock.NowMs);
                System.Threading.Thread.Sleep(5);
            }
            Assert.True(client.Servers.Count == 1, "loopback server not discovered within 2 s");
            Assert.Equal("loopback", client.Servers[0].Name);
        }
        finally
        {
            client.Stop();
            client.Dispose();
        }
    }
}
