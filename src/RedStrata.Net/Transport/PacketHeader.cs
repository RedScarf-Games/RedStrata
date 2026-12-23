using System;
using System.Buffers.Binary;

namespace RedStrata.Net.Transport;

/// <summary>
/// Transport packet header. Layout (21 bytes, little-endian):
/// [type u8][session token u64][packet seq u32][ack u32][ack bitfield u32].
/// The header is passed as AAD to the packet protector; the sealed body follows it.
/// </summary>
public static class PacketHeader
{
    /// <summary>Header size in bytes.</summary>
    public const int Size = 21;

    /// <summary>Data packet carrying message frames and/or acks.</summary>
    public const byte TypeData = 0x20;

    /// <summary>Disconnect packet; body holds a single reason byte.</summary>
    public const byte TypeDisconnect = 0x21;

    /// <summary>Writes a header into <paramref name="dest"/>, which must hold at least <see cref="Size"/> bytes.</summary>
    public static void Write(Span<byte> dest, byte type, ulong token, uint seq32, uint ack, uint ackBits)
    {
        dest[0] = type;
        BinaryPrimitives.WriteUInt64LittleEndian(dest.Slice(1, 8), token);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(9, 4), seq32);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(13, 4), ack);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(17, 4), ackBits);
    }

    /// <summary>Parses a header. Returns false when the datagram is too short or the type is not a transport type.</summary>
    public static bool TryRead(ReadOnlySpan<byte> src, out byte type, out ulong token, out uint seq32, out uint ack, out uint ackBits)
    {
        type = 0; token = 0; seq32 = 0; ack = 0; ackBits = 0;
        if (src.Length < Size) return false;
        type = src[0];
        if (type != TypeData && type != TypeDisconnect) return false;
        token = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(1, 8));
        seq32 = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(9, 4));
        ack = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(13, 4));
        ackBits = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(17, 4));
        return true;
    }

    /// <summary>
    /// Reconstructs a full 64-bit sequence from its 32-bit wire value, choosing the value
    /// closest to <paramref name="highest"/> (the highest sequence seen so far).
    /// </summary>
    public static ulong Reconstruct(uint wire, ulong highest)
    {
        ulong candidate = (highest & ~0xFFFFFFFFUL) | wire;
        // Pick among candidate and its neighbours within the same 2^32 window.
        ulong best = candidate;
        long bestDist = Distance(candidate, highest);
        if (candidate >= 0x100000000UL)
        {
            ulong lower = candidate - 0x100000000UL;
            long d = Distance(lower, highest);
            if (d < bestDist) { best = lower; bestDist = d; }
        }
        ulong upper = candidate + 0x100000000UL;
        long du = Distance(upper, highest);
        if (du < bestDist) { best = upper; }
        return best;
    }

    private static long Distance(ulong a, ulong b) => a >= b ? (long)(a - b) : -(long)(b - a);
}
