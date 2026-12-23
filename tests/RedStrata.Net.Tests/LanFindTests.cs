using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using RedStrata.Net.Discovery;
using RedStrata.Testing;

namespace RedStrata.Net.Tests;

/// <summary>
/// <see cref="LanDiscovery.Find"/> binds all interfaces and broadcasts, so only its arguments and its waiting part
/// are tested here, the latter over loopback.
/// </summary>
public sealed class LanFindTests
{
    private const ulong Proto = 0x46494E44;

    private sealed class Clock : IClock
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();

        public long NowMs => _watch.ElapsedMilliseconds;
    }

    [Test]
    public void RejectsBadArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LanDiscovery.Find(Proto, 1, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => LanDiscovery.Find(Proto, 1, TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => LanDiscovery.Find(Proto, 1, TimeSpan.FromSeconds(61)));
        Assert.Throws<ArgumentOutOfRangeException>(() => LanDiscovery.Find(Proto, 1, TimeSpan.FromSeconds(1), 0));
    }

    [Test]
    public void ReturnsEmptyAfterTimeout()
    {
        using var silent = new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0));
        var time = Stopwatch.StartNew();
        Assert.Equal(0, Collect(silent.LocalAddress, TimeSpan.FromMilliseconds(100), first: true).Count);
        Assert.True(time.ElapsedMilliseconds >= 90, "returned early");
    }

    [Test]
    public void FirstReturnsBeforeTimeout()
    {
        var clock = new Clock();
        using var server = new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0));
        using var responder = new LanDiscoveryResponder(null, clock, Proto, 1, (ushort)server.LocalAddress.Port);
        responder.ServerName = "found";
        responder.SetFingerprint(new byte[32]);

        using var stop = new ManualResetEventSlim();
        var pump = new Thread(() =>
        {
            var buffer = new byte[2048];
            while (!stop.Wait(5))
            {
                int n = server.Receive(buffer, out NetAddress from);
                if (n >= 0) responder.TryHandle(from, buffer.AsSpan(0, n), server);
            }
        });
        pump.Start();
        try
        {
            var time = Stopwatch.StartNew();
            IReadOnlyList<DiscoveredServer> found = Collect(server.LocalAddress, TimeSpan.FromSeconds(30), first: true);
            Assert.True(time.ElapsedMilliseconds < 15_000, "waited for the timeout");
            Assert.Equal(1, found.Count);
            Assert.Equal("found", found[0].Name);
            Assert.Equal(server.LocalAddress, found[0].Address);
        }
        finally
        {
            stop.Set();
            pump.Join();
        }
    }

    private static IReadOnlyList<DiscoveredServer> Collect(NetAddress target, TimeSpan timeout, bool first)
    {
        var clock = new Clock();
        using var search = new LanDiscovery(new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0)), clock, target, Proto, 1);
        return LanDiscovery.Collect(search, clock, timeout, first);
    }
}
