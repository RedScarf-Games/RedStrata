using System;

namespace RedStrata.Net;

/// <summary>
/// Non-blocking datagram transport. Implementations: <see cref="UdpDatagramSocket"/>,
/// <see cref="SimulatedNetwork"/> endpoints and loopback pairs.
/// </summary>
public interface IDatagramSocket : IDisposable
{
    /// <summary>Local address of this socket.</summary>
    NetAddress LocalAddress { get; }

    /// <summary>Sends one datagram. Returns false if it could not be queued or sent.</summary>
    bool Send(ReadOnlySpan<byte> data, in NetAddress to);

    /// <summary>
    /// Receives one pending datagram into <paramref name="buffer"/>. Returns the byte count,
    /// or -1 when nothing is pending. Never blocks.
    /// </summary>
    int Receive(Span<byte> buffer, out NetAddress from);
}

/// <summary>Helpers for time-driven transports.</summary>
public interface IClock
{
    /// <summary>Current time in milliseconds on a monotonic timeline.</summary>
    long NowMs { get; }
}
