using System;
using System.Buffers.Binary;
using System.Text;

namespace RedStrata.Net.Discovery;

/// <summary>A decoded discovery query (type 0x40).</summary>
/// <param name="ProtocolId">Protocol identifier the querier is looking for.</param>
/// <param name="ProtocolVersion">Protocol version of the querier.</param>
/// <param name="Nonce">Opaque value echoed by responders, used for RTT and matching.</param>
public readonly record struct DiscoveryQuery(ulong ProtocolId, uint ProtocolVersion, ulong Nonce);

/// <summary>A decoded discovery response (type 0x41).</summary>
public sealed class DiscoveryResponse
{
    /// <summary>Creates a response record.</summary>
    public DiscoveryResponse(ulong nonce, ulong protocolId, uint protocolVersion, ushort gamePort,
        ushort playerCount, ushort maxPlayers, string serverName, byte[] appInfo, byte[]? fingerprint)
    {
        Nonce = nonce;
        ProtocolId = protocolId;
        ProtocolVersion = protocolVersion;
        GamePort = gamePort;
        PlayerCount = playerCount;
        MaxPlayers = maxPlayers;
        ServerName = serverName;
        AppInfo = appInfo;
        Fingerprint = fingerprint;
    }

    /// <summary>Echoed query nonce.</summary>
    public ulong Nonce { get; }
    /// <summary>Protocol identifier of the server.</summary>
    public ulong ProtocolId { get; }
    /// <summary>Protocol version of the server.</summary>
    public uint ProtocolVersion { get; }
    /// <summary>UDP port on which the game (not discovery) is served.</summary>
    public ushort GamePort { get; }
    /// <summary>Current player count.</summary>
    public ushort PlayerCount { get; }
    /// <summary>Maximum player count.</summary>
    public ushort MaxPlayers { get; }
    /// <summary>Display name, at most <see cref="DiscoveryWire.MaxNameBytes"/> UTF-8 bytes.</summary>
    public string ServerName { get; }
    /// <summary>Opaque application blob, at most <see cref="DiscoveryWire.MaxAppBytes"/> bytes.</summary>
    public byte[] AppInfo { get; }
    /// <summary>Optional 32-byte identity fingerprint, or null.</summary>
    public byte[]? Fingerprint { get; }
}

/// <summary>
/// Binary wire format for LAN discovery. All integers are little endian.
/// Query: type(1) "RSDQ"(4) protocolId(8) protocolVersion(4) nonce(8) padLen(2) pad(padLen).
/// Response: type(1) "RSDR"(4) nonce(8) protocolId(8) protocolVersion(4) gamePort(2) players(2) max(2)
///   nameLen(1) name(n) appLen(2) app(m) fpFlag(1) [fingerprint(32)].
/// </summary>
public static class DiscoveryWire
{
    /// <summary>Default UDP port used for discovery.</summary>
    public const ushort DefaultPort = 17761;
    /// <summary>Query type byte.</summary>
    public const byte QueryType = PacketTypes.DiscoveryFirst;
    /// <summary>Response type byte.</summary>
    public const byte ResponseType = PacketTypes.DiscoveryFirst + 1;
    /// <summary>Size of a query before padding.</summary>
    public const int QueryHeaderSize = 27;
    /// <summary>Size every query is padded to. Responses are at most 4 times this.</summary>
    public const int QueryPadTo = 128;
    /// <summary>Maximum response size in bytes.</summary>
    public const int MaxResponseSize = 512;
    /// <summary>Maximum server name length in UTF-8 bytes.</summary>
    public const int MaxNameBytes = 64;
    /// <summary>Maximum application blob length in bytes.</summary>
    public const int MaxAppBytes = 256;
    /// <summary>Length of the identity fingerprint.</summary>
    public const int FingerprintSize = 32;

    private static ReadOnlySpan<byte> QueryMagic => "RSDQ"u8;
    private static ReadOnlySpan<byte> ResponseMagic => "RSDR"u8;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Encodes a padded query into <paramref name="dest"/>; returns the number of bytes written.</summary>
    public static int EncodeQuery(Span<byte> dest, ulong protocolId, uint protocolVersion, ulong nonce)
    {
        if (dest.Length < QueryPadTo) throw new ArgumentException("Destination too small.", nameof(dest));
        dest[..QueryPadTo].Clear();
        dest[0] = QueryType;
        QueryMagic.CopyTo(dest[1..5]);
        BinaryPrimitives.WriteUInt64LittleEndian(dest[5..13], protocolId);
        BinaryPrimitives.WriteUInt32LittleEndian(dest[13..17], protocolVersion);
        BinaryPrimitives.WriteUInt64LittleEndian(dest[17..25], nonce);
        BinaryPrimitives.WriteUInt16LittleEndian(dest[25..27], (ushort)(QueryPadTo - QueryHeaderSize));
        return QueryPadTo;
    }

    /// <summary>Returns the byte length of the longest prefix of <paramref name="s"/> that fits in <paramref name="maxBytes"/> and ends on a code-point boundary.</summary>
    public static int FitUtf8(string s, int maxBytes)
    {
        int total = Encoding.UTF8.GetByteCount(s);
        if (total <= maxBytes) return total;
        int bytes = 0;
        for (int i = 0; i < s.Length; i++)
        {
            int cp = 1;
            char c = s[i];
            int w = 1;
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { w = 2; cp = 2; }
            int size = Encoding.UTF8.GetByteCount(s.AsSpan(i, cp));
            if (bytes + size > maxBytes) break;
            bytes += size;
            i += w - 1;
        }
        return bytes;
    }

    /// <summary>Writes the same code-point-aligned prefix that <see cref="FitUtf8"/> measures; returns bytes written.</summary>
    private static int WriteUtf8Prefix(string s, Span<byte> dest, int maxBytes)
    {
        int bytes = 0;
        for (int i = 0; i < s.Length;)
        {
            int w = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
            int size = Encoding.UTF8.GetByteCount(s.AsSpan(i, w));
            if (bytes + size > maxBytes) break;
            Encoding.UTF8.GetBytes(s.AsSpan(i, w), dest.Slice(bytes, size));
            bytes += size;
            i += w;
        }
        return bytes;
    }

    /// <summary>Decodes and validates a query. Returns false for any malformed packet.</summary>
    public static bool TryDecodeQuery(ReadOnlySpan<byte> d, out DiscoveryQuery query)
    {
        query = default;
        if (d.Length < QueryHeaderSize || d.Length > QueryPadTo) return false;
        if (d[0] != QueryType || !d.Slice(1, 4).SequenceEqual(QueryMagic)) return false;
        int padLen = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(25, 2));
        if (padLen != d.Length - QueryHeaderSize) return false;
        query = new DiscoveryQuery(
            BinaryPrimitives.ReadUInt64LittleEndian(d.Slice(5, 8)),
            BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(13, 4)),
            BinaryPrimitives.ReadUInt64LittleEndian(d.Slice(17, 8)));
        return true;
    }

    /// <summary>Encodes a response into <paramref name="dest"/>; returns the number of bytes written.</summary>
    /// <remarks>Name and application blob are truncated to their maxima; invalid lengths are clamped.</remarks>
    public static int EncodeResponse(Span<byte> dest, ulong nonce, ulong protocolId, uint protocolVersion,
        ushort gamePort, ushort playerCount, ushort maxPlayers, string serverName, ReadOnlySpan<byte> appInfo,
        ReadOnlySpan<byte> fingerprint)
    {
        if (dest.Length < MaxResponseSize) throw new ArgumentException("Destination too small.", nameof(dest));
        int p = 0;
        dest[p++] = ResponseType;
        ResponseMagic.CopyTo(dest.Slice(p, 4)); p += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(dest.Slice(p, 8), nonce); p += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(dest.Slice(p, 8), protocolId); p += 8;
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(p, 4), protocolVersion); p += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(p, 2), gamePort); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(p, 2), playerCount); p += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(p, 2), maxPlayers); p += 2;

        int nameLen = FitUtf8(serverName ?? string.Empty, MaxNameBytes);
        dest[p++] = (byte)nameLen;
        WriteUtf8Prefix(serverName ?? string.Empty, dest.Slice(p, nameLen), nameLen);
        // WriteUtf8Prefix writes the same prefix FitUtf8 measured: exactly nameLen bytes of valid UTF-8.
        p += nameLen;

        int appLen = Math.Min(appInfo.Length, MaxAppBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(p, 2), (ushort)appLen); p += 2;
        appInfo[..appLen].CopyTo(dest.Slice(p, appLen)); p += appLen;

        if (fingerprint.Length == FingerprintSize)
        {
            dest[p++] = 1;
            fingerprint.CopyTo(dest.Slice(p, FingerprintSize)); p += FingerprintSize;
        }
        else
        {
            dest[p++] = 0;
        }
        return p;
    }

    /// <summary>Decodes and validates a response. Returns false for any malformed packet.</summary>
    public static bool TryDecodeResponse(ReadOnlySpan<byte> d, out DiscoveryResponse? response)
    {
        response = null;
        if (d.Length < 32 || d.Length > MaxResponseSize) return false;
        if (d[0] != ResponseType || !d.Slice(1, 4).SequenceEqual(ResponseMagic)) return false;
        int p = 5;
        ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(d.Slice(p, 8)); p += 8;
        ulong protocolId = BinaryPrimitives.ReadUInt64LittleEndian(d.Slice(p, 8)); p += 8;
        uint protocolVersion = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(p, 4)); p += 4;
        ushort gamePort = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(p, 2)); p += 2;
        ushort players = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(p, 2)); p += 2;
        ushort max = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(p, 2)); p += 2;

        int nameLen = d[p++];
        if (nameLen > MaxNameBytes || p + nameLen + 2 > d.Length) return false;
        string name;
        try
        {
            name = StrictUtf8.GetString(d.Slice(p, nameLen));
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        p += nameLen;

        int appLen = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(p, 2)); p += 2;
        if (appLen > MaxAppBytes || p + appLen + 1 > d.Length) return false;
        byte[] app = d.Slice(p, appLen).ToArray();
        p += appLen;

        byte flag = d[p++];
        byte[]? fp = null;
        if (flag == 1)
        {
            if (p + FingerprintSize != d.Length) return false;
            fp = d.Slice(p, FingerprintSize).ToArray();
        }
        else if (flag != 0 || p != d.Length)
        {
            return false;
        }

        response = new DiscoveryResponse(nonce, protocolId, protocolVersion, gamePort, players, max, name, app, fp);
        return true;
    }
}
