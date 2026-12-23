using System;
using System.Buffers.Binary;

namespace RedStrata.Net.Transport;

/// <summary>
/// Message frame header. Frames are the unit of reliability; a packet body is a
/// concatenation of frames (see <see cref="FrameCodec"/> for the wire layout).
/// </summary>
internal struct FrameHeader
{
    /// <summary>Channel index within the connection's channel table.</summary>
    public byte Channel;
    /// <summary>True when the frame is retransmitted until acknowledged.</summary>
    public bool Reliable;
    /// <summary>True when the frame carries one fragment of a larger message.</summary>
    public bool Fragment;
    /// <summary>Per-channel message sequence (u16, wraps).</summary>
    public ushort Seq;
    /// <summary>Fragment group id; equals the low 16 bits of the message sequence.</summary>
    public ushort Group;
    /// <summary>Fragment index, 0-based; 0 when not fragmented.</summary>
    public ushort Index;
    /// <summary>Fragment count; 1 when not fragmented.</summary>
    public ushort Count;
    /// <summary>Payload length in bytes.</summary>
    public int Length;
}

/// <summary>Result of decoding one frame from a packet body.</summary>
internal enum ParseStatus : byte
{
    /// <summary>A frame was decoded.</summary>
    Frame = 0,
    /// <summary>The body is fully consumed.</summary>
    End = 1,
    /// <summary>The body is malformed; the whole packet must be rejected.</summary>
    Malformed = 2,
}

/// <summary>
/// Message frame codec. Layout:
/// <c>[channel u8][flags u8][msg seq u16]</c> then, when the fragment flag is set,
/// <c>[group u16][index u16][count u16]</c>, then <c>[length varint][payload]</c>.
/// Flags: bit0 reliable, bit1 fragment; other bits must be zero. Varint is LEB128, at most 4 bytes.
/// Fragments exist only on reliable channels; the reliable flag must match the channel kind.
/// </summary>
internal static class FrameCodec
{
    /// <summary>Flag bit: frame is reliable.</summary>
    public const byte FlagReliable = 0x01;
    /// <summary>Flag bit: frame carries a fragment.</summary>
    public const byte FlagFragment = 0x02;
    /// <summary>Header size without fragment fields.</summary>
    public const int UnfragmentedHeaderSize = 4;
    /// <summary>Header size with fragment fields (excluding length varint).</summary>
    public const int FragmentHeaderSize = 10;
    /// <summary>Largest possible frame overhead (fragment header plus 4-byte length varint).</summary>
    public const int MaxHeaderSize = 14;
    /// <summary>Lower bound on a fragment's payload; bounds the fragment count a receiver accepts.</summary>
    public const int MinFragmentBytes = 64;
    /// <summary>Maximum length varint size in bytes.</summary>
    public const int MaxVarintBytes = 4;

    /// <summary>True for reliable channel kinds.</summary>
    public static bool IsReliable(ChannelKind kind) => kind == ChannelKind.ReliableOrdered || kind == ChannelKind.ReliableUnordered;

    /// <summary>Largest fragment count a receiver accepts for messages up to <paramref name="maxMessageSize"/>.</summary>
    public static int MaxFragments(int maxMessageSize) => Math.Min(ushort.MaxValue, (maxMessageSize + MinFragmentBytes - 1) / MinFragmentBytes);

    /// <summary>Encoded size of a LEB128 varint.</summary>
    public static int VarintSize(uint value)
    {
        int n = 1;
        while (value >= 0x80) { value >>= 7; n++; }
        return n;
    }

    /// <summary>Total encoded size of a frame.</summary>
    public static int FrameSize(bool fragment, int length) =>
        (fragment ? FragmentHeaderSize : UnfragmentedHeaderSize) + VarintSize((uint)length) + length;

    /// <summary>Appends a frame at <paramref name="offset"/>; returns false (nothing written) when it does not fit.</summary>
    public static bool TryWrite(Span<byte> body, ref int offset, in FrameHeader h, ReadOnlySpan<byte> payload)
    {
        int size = FrameSize(h.Fragment, payload.Length);
        if (body.Length - offset < size) return false;
        Span<byte> d = body.Slice(offset, size);
        d[0] = h.Channel;
        d[1] = (byte)((h.Reliable ? FlagReliable : 0) | (h.Fragment ? FlagFragment : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(d.Slice(2, 2), h.Seq);
        int p = UnfragmentedHeaderSize;
        if (h.Fragment)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(d.Slice(4, 2), h.Group);
            BinaryPrimitives.WriteUInt16LittleEndian(d.Slice(6, 2), h.Index);
            BinaryPrimitives.WriteUInt16LittleEndian(d.Slice(8, 2), h.Count);
            p = FragmentHeaderSize;
        }
        p += WriteVarint(d.Slice(p), (uint)payload.Length);
        payload.CopyTo(d.Slice(p));
        offset += size;
        return true;
    }

    /// <summary>
    /// Decodes the frame at <paramref name="pos"/> and advances it. All bounds, channel, flag,
    /// fragment and length checks happen here; malformed input never throws.
    /// </summary>
    public static ParseStatus Parse(ReadOnlySpan<byte> body, ref int pos, ChannelKind[] kinds, int maxMessageSize, out FrameHeader h, out ReadOnlySpan<byte> payload)
    {
        h = default;
        payload = default;
        if (pos == body.Length) return ParseStatus.End;
        if (body.Length - pos < UnfragmentedHeaderSize) return ParseStatus.Malformed;
        byte channel = body[pos];
        byte flags = body[pos + 1];
        if (channel >= kinds.Length || (flags & ~(FlagReliable | FlagFragment)) != 0) return ParseStatus.Malformed;
        bool reliable = (flags & FlagReliable) != 0;
        bool fragment = (flags & FlagFragment) != 0;
        if (reliable != IsReliable(kinds[channel]) || (fragment && !reliable)) return ParseStatus.Malformed;

        ushort seq = ReadU16(body, pos + 2);
        int p = pos + UnfragmentedHeaderSize;
        ushort group = seq, index = 0, count = 1;
        if (fragment)
        {
            if (body.Length - p < 6) return ParseStatus.Malformed;
            group = ReadU16(body, p);
            index = ReadU16(body, p + 2);
            count = ReadU16(body, p + 4);
            p += 6;
            if (group != seq || count < 2 || count > MaxFragments(maxMessageSize) || index >= count) return ParseStatus.Malformed;
        }

        uint length = 0;
        int shift = 0;
        for (int n = 0; ; n++)
        {
            if (p >= body.Length || n >= MaxVarintBytes) return ParseStatus.Malformed;
            byte b = body[p++];
            length |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        if (length > (uint)(body.Length - p) || length > (uint)maxMessageSize) return ParseStatus.Malformed;

        h = new FrameHeader
        {
            Channel = channel,
            Reliable = reliable,
            Fragment = fragment,
            Seq = seq,
            Group = group,
            Index = index,
            Count = count,
            Length = (int)length,
        };
        payload = body.Slice(p, (int)length);
        pos = p + (int)length;
        return ParseStatus.Frame;
    }

    /// <summary>Checks a whole packet body without delivering anything. False when any frame is malformed.</summary>
    public static bool Validate(ReadOnlySpan<byte> body, ChannelKind[] kinds, int maxMessageSize)
    {
        int pos = 0;
        while (true)
        {
            ParseStatus st = Parse(body, ref pos, kinds, maxMessageSize, out _, out _);
            if (st == ParseStatus.End) return true;
            if (st == ParseStatus.Malformed) return false;
        }
    }

    /// <summary>
    /// Expands a 16-bit sequence to the 64-bit value nearest to <paramref name="reference"/>
    /// (signed distance within +/-32768).
    /// </summary>
    public static long Reconstruct(ushort wire, long reference)
    {
        int diff = (wire - (int)(reference & 0xFFFF)) & 0xFFFF;
        if (diff >= 0x8000) diff -= 0x10000;
        return reference + diff;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> s, int p) => BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(p, 2));

    private static int WriteVarint(Span<byte> dest, uint value)
    {
        int n = 0;
        while (value >= 0x80)
        {
            dest[n++] = (byte)(value | 0x80);
            value >>= 7;
        }
        dest[n++] = (byte)value;
        return n;
    }
}
