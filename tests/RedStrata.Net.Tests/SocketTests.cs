using System;
using System.Net;
using System.Net.Sockets;
using RedStrata.Net;
using RedStrata.Testing;

/// <summary>Loopback and UDP datagram socket behaviour.</summary>
public sealed class SocketTests
{
    [Test]
    public void SocketLoopbackRoundTrip()
    {
        var (a, b) = Loopback.CreatePair();
        try
        {
            var payload = new byte[] { 1, 2, 3, 4, 5 };
            Assert.True(a.Send(payload, b.LocalAddress));
            Span<byte> buf = stackalloc byte[64];
            int n = b.Receive(buf, out NetAddress from);
            Assert.Equal(payload.Length, n);
            Assert.SequenceEqual(payload, buf.Slice(0, n).ToArray());
            Assert.Equal(a.LocalAddress, from);

            Assert.True(b.Send(new byte[] { 9 }, a.LocalAddress));
            Assert.Equal(1, a.Receive(buf, out _));
            Assert.Equal(-1, a.Receive(buf, out _));
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    [Test]
    public void SocketLoopbackFullQueueRejectsSend()
    {
        var (a, b) = Loopback.CreatePair(capacity: 2, maxDatagram: 16);
        try
        {
            var one = new byte[] { 1 };
            Assert.True(a.Send(one, b.LocalAddress));
            Assert.True(a.Send(one, b.LocalAddress));
            Assert.False(a.Send(one, b.LocalAddress));
            Span<byte> buf = stackalloc byte[16];
            Assert.Equal(1, b.Receive(buf, out _));
            Assert.True(a.Send(one, b.LocalAddress));
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    [Test]
    public void SocketLoopbackRejectsOversize()
    {
        var (a, b) = Loopback.CreatePair(capacity: 4, maxDatagram: 100);
        try
        {
            Assert.False(a.Send(new byte[101], b.LocalAddress));
            Assert.True(a.Send(new byte[100], b.LocalAddress));
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    [Test]
    public void SocketLoopbackDisposeStopsSend()
    {
        var (a, b) = Loopback.CreatePair();
        a.Dispose();
        Assert.False(a.Send(new byte[] { 1 }, b.LocalAddress));
        b.Dispose();
    }

    [Test]
    public void SocketLoopbackZeroAllocationOver10000Datagrams()
    {
        var (a, b) = Loopback.CreatePair(capacity: 16, maxDatagram: 256);
        try
        {
            var payload = new byte[128];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)i;
            Span<byte> buf = stackalloc byte[256];
            NetAddress bAddr = b.LocalAddress;

            using NoGcScope noGc = NoGcScope.Enter();
            // Warm up once so one-time costs are excluded.
            a.Send(payload, bAddr);
            b.Receive(buf, out _);

            long before = GC.GetAllocatedBytesForCurrentThread();
            int received = 0;
            for (int i = 0; i < 10_000; i++)
            {
                Assert.True(a.Send(payload, bAddr));
                received += b.Receive(buf, out _) == payload.Length ? 1 : 0;
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(10_000, received);
            Assert.Equal(0L, allocated);
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    [Test]
    public void SocketUdpPortZeroBindReportsRealPort()
    {
        IDatagramSocket? s = TryBind();
        if (s is null) return;
        try
        {
            Assert.True(s.LocalAddress.Port != 0);
        }
        finally
        {
            s.Dispose();
        }
    }

    [Test]
    public void SocketUdpRoundTripBothDirections()
    {
        IDatagramSocket? a = TryBind();
        if (a is null) return;
        IDatagramSocket? b = TryBind();
        if (b is null) { a.Dispose(); return; }
        try
        {
            var payload = new byte[] { 10, 20, 30 };
            Assert.True(a.Send(payload, b.LocalAddress));
            Span<byte> buf = stackalloc byte[64];
            int n = WaitReceive(b, buf, out NetAddress from);
            Assert.Equal(payload.Length, n);
            Assert.Equal(a.LocalAddress.Port, from.Port);

            Assert.True(b.Send(new byte[] { 77 }, from));
            int m = WaitReceive(a, buf, out _);
            Assert.Equal(1, m);
            Assert.Equal(77, buf[0]);
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    [Test]
    public void SocketUdpSteadyStateAllocationIsBounded()
    {
        IDatagramSocket? a = TryBind();
        if (a is null) return;
        IDatagramSocket? b = TryBind();
        if (b is null) { a.Dispose(); return; }
        try
        {
            var payload = new byte[64];
            Span<byte> buf = stackalloc byte[256];
            NetAddress bAddr = b.LocalAddress;
            NetAddress aAddr = a.LocalAddress;

            using NoGcScope noGc = NoGcScope.Enter();
            // Warm up: populates the peer caches for both directions.
            a.Send(payload, bAddr);
            WaitReceive(b, buf, out _);
            b.Send(payload, aAddr);
            WaitReceive(a, buf, out _);

            const int rounds = 1000;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < rounds; i++)
            {
                a.Send(payload, bAddr);
                WaitReceive(b, buf, out _);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Console.WriteLine($"  UDP steady-state allocation: {allocated} bytes over {rounds} datagrams");
            // Bound: no per-datagram managed allocation beyond a small constant.
            Assert.True(allocated < rounds * 16L, $"allocated {allocated} bytes");
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    [Test]
    public void SocketUdpSendToClosedPortDoesNotThrowOnReceive()
    {
        IDatagramSocket? a = TryBind();
        if (a is null) return;
        try
        {
            // Find a port that is currently closed by binding and releasing it.
            int closedPort;
            using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                closedPort = ((IPEndPoint)probe.LocalEndPoint!).Port;
            }
            var closed = NetAddress.FromIp(new IPEndPoint(IPAddress.Loopback, closedPort));

            a.Send(new byte[] { 1, 2, 3 }, closed);
            // Give the stack time to deliver the ICMP unreachable, then receive must not throw.
            System.Threading.Thread.Sleep(50);
            Span<byte> buf = stackalloc byte[64];
            int n = a.Receive(buf, out _);
            Assert.True(n <= 0);
        }
        finally
        {
            a.Dispose();
        }
    }

    private static IDatagramSocket? TryBind()
    {
        try
        {
            return new UdpDatagramSocket(new IPEndPoint(IPAddress.Loopback, 0));
        }
        catch (SocketException ex)
        {
            Console.WriteLine($"  skipped: UDP bind not permitted ({ex.SocketErrorCode})");
            return null;
        }
    }

    private static int WaitReceive(IDatagramSocket s, Span<byte> buf, out NetAddress from)
    {
        for (int i = 0; i < 200; i++)
        {
            int n = s.Receive(buf, out from);
            if (n >= 0) return n;
            System.Threading.Thread.Sleep(5);
        }
        from = default;
        return -1;
    }
}
