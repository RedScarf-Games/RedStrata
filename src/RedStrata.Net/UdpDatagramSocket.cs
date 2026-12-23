using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace RedStrata.Net;

/// <summary>
/// UDP implementation of <see cref="IDatagramSocket"/> over System.Net.Sockets.
/// Supports IPv4 and IPv6 (dual-stack on IPv6Any). In poll mode (default) <see cref="Receive"/>
/// polls the socket without blocking. With <c>backgroundReceive</c> a thread drains incoming
/// datagrams into a bounded queue. Steady-state send and poll-mode receive from known peers
/// do not allocate. <see cref="Send"/> and poll-mode <see cref="Receive"/> must be called from one thread.
/// </summary>
public sealed class UdpDatagramSocket : IDatagramSocket
{
    /// <summary>Maximum datagram size accepted from the wire.</summary>
    public const int MaxDatagram = 1500;

    /// <summary>Receive calls that failed with a socket error (poll mode and background thread).</summary>
    public long ReceiveErrors { get; private set; }

    /// <summary>Datagrams discarded because they exceeded the wire or caller buffer size.</summary>
    public long OversizeDrops { get; private set; }

    /// <summary>Upper bound on cached peer address entries per direction.</summary>
    private const int MaxCachedPeers = 4096;

    /// <summary>Bytes reserved for a raw socket address (IPv6 needs 28).</summary>
    private const int SocketAddressBufferSize = 32;

    /// <summary>Windows SIO_UDP_CONNRESET control code.</summary>
    private const int SioUdpConnReset = -1744830452;

    private readonly Socket _socket;
    private readonly bool _background;
    private readonly ConcurrentQueue<QueuedDatagram> _queue = new();
    private readonly Thread? _thread;
    private readonly PeerCache _receivePeers;
    private readonly Dictionary<NetAddress, SocketAddress> _sendAddresses = new();
    private volatile bool _disposed;
    private readonly NetAddress _local;

    private sealed class QueuedDatagram
    {
        public byte[] Data = System.Array.Empty<byte>();
        public int Length;
        public NetAddress From;
    }

    /// <summary>Binds a UDP socket. Use port 0 for an ephemeral port.</summary>
    /// <param name="bind">Local endpoint. IPv6Any enables dual-stack when supported.</param>
    /// <param name="backgroundReceive">If true, a thread drains incoming datagrams into a queue.</param>
    public UdpDatagramSocket(IPEndPoint bind, bool backgroundReceive = false)
    {
        _socket = new Socket(bind.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (bind.AddressFamily == AddressFamily.InterNetworkV6)
                _socket.DualMode = true;
            DisableWindowsConnReset(_socket);
            _socket.Bind(bind);
            _socket.SendBufferSize = 1 << 18;
            _socket.ReceiveBufferSize = 1 << 18;
            // Read after binding so port 0 yields the real ephemeral port.
            _local = NetAddress.FromIp((IPEndPoint)_socket.LocalEndPoint!);
        }
        catch
        {
            _socket.Close();
            throw;
        }

        _receivePeers = new PeerCache(_socket.AddressFamily);
        _background = backgroundReceive;
        _socket.Blocking = _background;
        if (_background)
        {
            _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "RedStrata.Net.UdpRecv" };
            _thread.Start();
        }
    }

    /// <inheritdoc />
    public NetAddress LocalAddress => _local;

    /// <summary>Whether a background receive thread is in use.</summary>
    public bool IsBackground => _background;

    /// <inheritdoc />
    public bool Send(ReadOnlySpan<byte> data, in NetAddress to)
    {
        if (_disposed || !to.IsIp || data.Length > MaxDatagram) return false;
        try
        {
            SocketAddress? sa = ResolveSendAddress(to);
            if (sa is null) return false;
            return _socket.SendTo(data, SocketFlags.None, sa) == data.Length;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Returns a cached raw address for <paramref name="to"/>, creating it on a miss.</summary>
    private SocketAddress? ResolveSendAddress(NetAddress to)
    {
        if (_sendAddresses.TryGetValue(to, out SocketAddress? cached)) return cached;
        IPEndPoint ep = to.EndPoint!;
        if (ep.AddressFamily != _socket.AddressFamily)
        {
            // Dual-stack IPv6 socket: map IPv4 destinations; otherwise the family cannot be reached.
            if (_socket.AddressFamily != AddressFamily.InterNetworkV6) return null;
            ep = new IPEndPoint(ep.Address.MapToIPv6(), ep.Port);
        }
        SocketAddress sa = ep.Serialize();
        if (_sendAddresses.Count >= MaxCachedPeers) _sendAddresses.Clear();
        _sendAddresses[to] = sa;
        return sa;
    }

    /// <inheritdoc />
    public int Receive(Span<byte> buffer, out NetAddress from)
    {
        from = default;
        if (_disposed) return -1;
        if (_background)
        {
            if (!_queue.TryDequeue(out var q)) return -1;
            int n = Math.Min(q.Length, buffer.Length);
            q.Data.AsSpan(0, n).CopyTo(buffer);
            from = q.From;
            return n;
        }
        try
        {
            if (!_socket.Poll(0, SelectMode.SelectRead)) return -1;
            Span<byte> tmp = stackalloc byte[MaxDatagram + 1];
            int n = _socket.ReceiveFrom(tmp, SocketFlags.None, _receivePeers.Scratch);
            // Oversize for the wire or for the caller: drop.
            if (n > MaxDatagram || n > buffer.Length)
            {
                OversizeDrops++;
                return -1;
            }
            if (n <= 0) return -1;
            tmp.Slice(0, n).CopyTo(buffer);
            from = _receivePeers.Resolve();
            return n;
        }
        catch (SocketException)
        {
            // Transient errors (e.g. ICMP unreachable reported on a previous send) are not fatal.
            ReceiveErrors++;
            return -1;
        }
        catch (ObjectDisposedException)
        {
            return -1;
        }
    }

    private void ReceiveLoop()
    {
        var buf = new byte[MaxDatagram + 1];
        var peers = new PeerCache(_socket.AddressFamily);
        while (!_disposed)
        {
            try
            {
                int n = _socket.ReceiveFrom(buf.AsSpan(), SocketFlags.None, peers.Scratch);
                if (n <= 0 || n > MaxDatagram) continue;
                // Bounded queue: drop under overload instead of growing without limit.
                if (_queue.Count >= MaxCachedPeers) continue;
                var copy = new byte[n];
                Buffer.BlockCopy(buf, 0, copy, 0, n);
                _queue.Enqueue(new QueuedDatagram { Data = copy, Length = n, From = peers.Resolve() });
            }
            catch (SocketException)
            {
                if (_disposed) break;
                Thread.Sleep(1);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    /// <summary>Enables or disables broadcast sends on this socket.</summary>
    public void EnableBroadcast(bool enable) => _socket.EnableBroadcast = enable;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _socket.Close();
        _thread?.Join(200);
    }

    /// <summary>
    /// On Windows, a received ICMP port-unreachable makes the next ReceiveFrom fail with
    /// WSAECONNRESET. Turning the behaviour off keeps the socket usable.
    /// </summary>
    private static void DisableWindowsConnReset(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            socket.IOControl((IOControlCode)SioUdpConnReset, new byte[] { 0 }, null);
        }
        catch (SocketException)
        {
            // Not supported on this stack; receive paths already tolerate the error.
        }
    }

    /// <summary>
    /// Maps raw socket addresses to <see cref="NetAddress"/> values. Lookups for known peers
    /// use a span key and do not allocate; entries are created on first sight of a peer.
    /// </summary>
    private sealed class PeerCache
    {
        private readonly AddressFamily _family;
        private readonly Dictionary<byte[], NetAddress> _map = new(SpanKeyComparer.Instance);

        internal PeerCache(AddressFamily family)
        {
            _family = family;
            Scratch = new SocketAddress(family, SocketAddressBufferSize);
        }

        /// <summary>Reusable buffer passed to ReceiveFrom; holds the sender after a receive.</summary>
        internal SocketAddress Scratch { get; }

        /// <summary>Resolves the sender currently held in <see cref="Scratch"/>.</summary>
        internal NetAddress Resolve()
        {
            int size = Scratch.Size;
            if (size <= 0 || size > SocketAddressBufferSize) return default;
            Span<byte> key = stackalloc byte[size];
            for (int i = 0; i < size; i++) key[i] = Scratch[i];

            var lookup = _map.GetAlternateLookup<ReadOnlySpan<byte>>();
            if (lookup.TryGetValue(key, out NetAddress hit)) return hit;

            EndPoint ep = new IPEndPoint(_family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0).Create(Scratch);
            if (ep is not IPEndPoint ip) return default;
            var addr = NetAddress.FromIp(ip);
            if (_map.Count >= MaxCachedPeers) _map.Clear();
            _map[key.ToArray()] = addr;
            return addr;
        }
    }

    /// <summary>Byte-sequence comparer that also supports span lookups.</summary>
    private sealed class SpanKeyComparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
    {
        internal static readonly SpanKeyComparer Instance = new();

        public bool Equals(byte[]? x, byte[]? y) => x is not null && y is not null && x.AsSpan().SequenceEqual(y);

        public int GetHashCode(byte[] obj) => GetHashCode((ReadOnlySpan<byte>)obj);

        public bool Equals(ReadOnlySpan<byte> alternate, byte[] other) => alternate.SequenceEqual(other);

        public int GetHashCode(ReadOnlySpan<byte> alternate)
        {
            uint h = 2166136261u;
            for (int i = 0; i < alternate.Length; i++) h = (h ^ alternate[i]) * 16777619u;
            return (int)h;
        }

        public byte[] Create(ReadOnlySpan<byte> alternate) => alternate.ToArray();
    }
}
