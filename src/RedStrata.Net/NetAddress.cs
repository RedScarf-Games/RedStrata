using System;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace RedStrata.Net;

/// <summary>
/// Opaque endpoint address. Either a real UDP endpoint (IPv4 or IPv6) or a simulated
/// endpoint key used by <see cref="SimulatedNetwork"/> and loopback pairs.
/// </summary>
public readonly struct NetAddress : IEquatable<NetAddress>
{
    /// <summary>Broadcast host marker for simulated networks.</summary>
    public const uint SimBroadcastHost = 0xFFFF_FFFFu;

    private const int FingerprintHexLength = 64;

    /// <summary>Longer than any valid text: a scoped IPv6 address, brackets, port and fingerprint.</summary>
    private const int MaxTextLength = 256;

    private readonly IPEndPoint? _endPoint;
    private readonly ulong _simKey;

    private NetAddress(IPEndPoint? endPoint, ulong simKey)
    {
        _endPoint = endPoint;
        _simKey = simKey;
    }

    /// <summary>True when this address wraps a real IP endpoint.</summary>
    public bool IsIp => _endPoint is not null;

    /// <summary>Real endpoint, or null for simulated addresses.</summary>
    public IPEndPoint? EndPoint => _endPoint;

    /// <summary>Simulated key (host &lt;&lt; 16 | port); zero for real endpoints.</summary>
    public ulong SimKey => _simKey;

    /// <summary>Creates a simulated address from a host id and port.</summary>
    public static NetAddress Sim(uint host, ushort port) => new(null, ((ulong)host << 16) | port);

    /// <summary>Wraps a real IP endpoint.</summary>
    public static NetAddress FromIp(IPEndPoint endPoint) => new(endPoint, 0);

    /// <summary>Simulated broadcast address on a given port.</summary>
    public static NetAddress SimBroadcast(ushort port) => Sim(SimBroadcastHost, port);

    /// <summary>
    /// Parses <c>host[:port][#fingerprint]</c>, where the fingerprint is the 64 hex digits of the server key hash.
    /// </summary>
    /// <remarks>
    /// The host is an IPv4 literal of four decimal parts without leading zeros, or an IPv6 literal (with an optional
    /// scope id). IPv6 needs brackets when a port follows (<c>[::1]:27500</c>); without brackets it has no port.
    /// Host names are not resolved, because DNS blocks: they return false. Surrounding blanks are not trimmed.
    /// <see cref="ToString"/> of an IP address with a non-zero port parses back to an equal address.
    /// Never throws.
    /// </remarks>
    /// <param name="text">Text to parse; null returns false.</param>
    /// <param name="defaultPort">Port used when the text has none. Zero makes the port in the text mandatory.</param>
    /// <param name="address">The parsed address, or the default value on failure.</param>
    /// <param name="fingerprint">The 32-byte fingerprint, or null when the text has none or on failure.</param>
    public static bool TryParse(string? text, ushort defaultPort, out NetAddress address, out byte[]? fingerprint)
    {
        address = default;
        fingerprint = null;
        if (text is null || text.Length > MaxTextLength) return false;

        ReadOnlySpan<char> host = text;
        ReadOnlySpan<char> hex = default;
        int hash = host.IndexOf('#');
        if (hash >= 0)
        {
            hex = host[(hash + 1)..];
            host = host[..hash];
            if (hex.Length != FingerprintHexLength) return false;
            foreach (char c in hex)
                if (!char.IsAsciiHexDigit(c)) return false;
        }

        if (!TryParseEndPoint(host, defaultPort, out IPEndPoint? endPoint)) return false;
        address = FromIp(endPoint);
        if (hash >= 0) fingerprint = Convert.FromHexString(hex);
        return true;
    }

    /// <summary>
    /// Parses <c>host[:port]</c> as the other overload does, and returns false when the text carries a fingerprint,
    /// so that a key pin is never silently dropped.
    /// </summary>
    public static bool TryParse(string? text, ushort defaultPort, out NetAddress address)
    {
        if (TryParse(text, defaultPort, out address, out byte[]? fingerprint) && fingerprint is null) return true;
        address = default;
        return false;
    }

    /// <summary>
    /// The text <c>address:port#fingerprint</c> that <see cref="TryParse(string, ushort, out NetAddress, out byte[])"/> reads: what a server shows,
    /// so that a player can give it to others. Without a fingerprint the text ends after the port.
    /// </summary>
    /// <param name="address">An IP address with a port. One that a server listens on, such as <c>0.0.0.0</c>, is of no use to others.</param>
    /// <param name="fingerprint">The 32 bytes of the hash of the server key, or empty for none.</param>
    /// <exception cref="ArgumentException">The address is a simulated one or has no port, or the fingerprint has another length.</exception>
    public static string Format(NetAddress address, ReadOnlySpan<byte> fingerprint)
    {
        if (address._endPoint is null || address._endPoint.Port == 0) throw new ArgumentException("Needs an IP address with a port.", nameof(address));
        if (fingerprint.Length is not (0 or FingerprintHexLength / 2)) throw new ArgumentException("A fingerprint has 32 bytes.", nameof(fingerprint));
        string text = address._endPoint.ToString();
        return fingerprint.IsEmpty ? text : text + "#" + Convert.ToHexStringLower(fingerprint);
    }

    private static bool TryParseEndPoint(ReadOnlySpan<char> text, ushort defaultPort, [NotNullWhen(true)] out IPEndPoint? endPoint)
    {
        endPoint = null;
        ReadOnlySpan<char> host = text;
        ReadOnlySpan<char> portText = default;
        bool hasPort = false;
        bool v6;
        if (text.StartsWith('['))
        {
            int close = text.IndexOf(']');
            if (close < 0) return false;
            host = text[1..close];
            ReadOnlySpan<char> rest = text[(close + 1)..];
            if (!rest.IsEmpty)
            {
                if (rest[0] != ':') return false;
                portText = rest[1..];
                hasPort = true;
            }
            v6 = true;
        }
        else
        {
            int colon = text.IndexOf(':');
            v6 = colon >= 0 && colon != text.LastIndexOf(':');
            if (!v6 && colon >= 0)
            {
                host = text[..colon];
                portText = text[(colon + 1)..];
                hasPort = true;
            }
        }

        int port = defaultPort;
        if (hasPort && !TryParseNumber(portText, ushort.MaxValue, out port)) return false;
        if (port == 0) return false;

        IPAddress? ip;
        if (v6)
        {
            if (!TryParseV6(host, out ip)) return false;
        }
        else
        {
            Span<byte> bytes = stackalloc byte[4];
            if (!TryParseV4(host, bytes)) return false;
            ip = new IPAddress(bytes);
        }

        endPoint = new IPEndPoint(ip, port);
        return true;
    }

    /// <summary>ASCII digits only, at most <paramref name="max"/>.</summary>
    private static bool TryParseNumber(ReadOnlySpan<char> text, int max, out int value)
    {
        value = 0;
        if (text.IsEmpty) return false;
        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c)) return false;
            value = value * 10 + (c - '0');
            if (value > max) return false;
        }
        return true;
    }

    /// <summary>Exactly four decimal parts. A leading zero is refused because some parsers read it as octal.</summary>
    private static bool TryParseV4(ReadOnlySpan<char> text, Span<byte> bytes)
    {
        for (int i = 0; i < 4; i++)
        {
            int dot = i < 3 ? text.IndexOf('.') : text.Length;
            if (dot < 0) return false;
            ReadOnlySpan<char> part = text[..dot];
            if (part.Length > 3 || (part.Length > 1 && part[0] == '0')) return false;
            if (!TryParseNumber(part, byte.MaxValue, out int value)) return false;
            bytes[i] = (byte)value;
            if (i < 3) text = text[(dot + 1)..];
        }
        return true;
    }

    private static bool TryParseV6(ReadOnlySpan<char> text, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        int percent = text.IndexOf('%');
        ReadOnlySpan<char> literal = percent < 0 ? text : text[..percent];

        // IPAddress.TryParse also takes brackets, ports and prefix lengths, so the characters are checked first.
        foreach (char c in literal)
            if (!char.IsAsciiHexDigit(c) && c != ':' && c != '.') return false;
        if (percent >= 0)
        {
            ReadOnlySpan<char> scope = text[(percent + 1)..];
            if (scope.IsEmpty) return false;
            foreach (char c in scope)
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '[' or ']' or '/' or '%') return false;
        }

        // An embedded IPv4 tail follows the same rules as a plain IPv4 literal.
        if (literal.Contains('.'))
        {
            Span<byte> tail = stackalloc byte[4];
            if (!TryParseV4(literal[(literal.LastIndexOf(':') + 1)..], tail)) return false;
        }

        return IPAddress.TryParse(text, out address) && address.AddressFamily == AddressFamily.InterNetworkV6;
    }

    /// <summary>True for the simulated broadcast address.</summary>
    public bool HostIsBroadcast => _endPoint is null && (uint)(_simKey >> 16) == SimBroadcastHost;

    /// <summary>Port component of this address.</summary>
    public ushort Port => _endPoint is not null ? (ushort)_endPoint.Port : (ushort)(_simKey & 0xFFFF);

    /// <summary>Host component of a simulated address.</summary>
    public uint SimHost => (uint)(_simKey >> 16);

    /// <summary>Stable 64-bit hash used for cookies and rate limiting buckets.</summary>
    public ulong HashKey
    {
        get
        {
            if (_endPoint is null) return _simKey ^ 0x9E37_79B9_7F4A_7C15UL;
            ulong h = 1469598103934665603UL;
            Span<byte> b = stackalloc byte[16];
            if (_endPoint.Address.TryWriteBytes(b, out int n))
            {
                for (int i = 0; i < n; i++) h = (h ^ b[i]) * 1099511628211UL;
            }
            h = (h ^ (uint)_endPoint.Port) * 1099511628211UL;
            return h;
        }
    }

    /// <summary>Writes a compact binary form (used for cookies). Returns bytes written (at most 19).</summary>
    public int WriteBytes(Span<byte> dest)
    {
        if (_endPoint is null)
        {
            if (dest.Length < 9) return 0;
            dest[0] = 0;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(dest.Slice(1), _simKey);
            return 9;
        }
        if (dest.Length < 3) return 0;
        dest[0] = _endPoint.AddressFamily == AddressFamily.InterNetworkV6 ? (byte)6 : (byte)4;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(1), (ushort)_endPoint.Port);
        int n = 0;
        Span<byte> ip = stackalloc byte[16];
        if (_endPoint.Address.TryWriteBytes(ip, out int w)) n = w;
        if (dest.Length < 3 + n) return 0;
        ip.Slice(0, n).CopyTo(dest.Slice(3));
        return 3 + n;
    }

    /// <inheritdoc />
    public bool Equals(NetAddress other)
    {
        if (_endPoint is null || other._endPoint is null)
            return _endPoint is null && other._endPoint is null && _simKey == other._simKey;
        return _endPoint.Equals(other._endPoint);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NetAddress a && Equals(a);

    /// <inheritdoc />
    public override int GetHashCode() => _endPoint is null ? _simKey.GetHashCode() : _endPoint.GetHashCode();

    /// <inheritdoc />
    public override string ToString() => _endPoint is not null ? _endPoint.ToString() : $"sim:{SimHost:X8}:{Port}";

    /// <summary>Equality operator.</summary>
    public static bool operator ==(NetAddress a, NetAddress b) => a.Equals(b);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(NetAddress a, NetAddress b) => !a.Equals(b);
}
