using System;
using System.Buffers;

namespace RedStrata.Net.Transport;

/// <summary>
/// Reassembles the fragmented messages of one reliable channel. A stored fragment is already
/// acknowledged, so a group is never dropped or expired: it stays until it completes or the
/// channel is cleared. An honest sender keeps every unfinished message within
/// <see cref="MaxGroups"/> consecutive sequence numbers and within the held-byte limit, so
/// anything outside these bounds makes <see cref="Add"/> report a broken peer.
/// </summary>
/// <remarks>
/// A group is charged the smallest length its message can have, which never exceeds the real
/// length. Its buffer is at most one fragment larger than that charge.
/// </remarks>
internal sealed class Reassembler
{
    /// <summary>Maximum concurrent reassembly groups; a group's slot is its sequence number modulo this.</summary>
    public const int MaxGroups = SendChannel.RingSize;

    private const int Mask = MaxGroups - 1;

    private struct Group
    {
        public bool Active;
        public bool HasLast;
        public ushort Seq;
        public int Count;
        public int FragSize; // 0 while only the last fragment is known.
        public int LastLength;
        public int Received;
        public int Charge;
        public byte[]? Buf; // While FragSize is 0 this holds the last fragment alone.
        public ulong[]? Bits;
    }

    private readonly int _maxMessageSize;
    private readonly long _maxHeldBytes;
    private Group[]? _groups;
    private long _inFlight;

    /// <summary>Creates a reassembler for messages up to <paramref name="maxMessageSize"/> holding at most <paramref name="maxHeldBytes"/>.</summary>
    public Reassembler(int maxMessageSize, long maxHeldBytes)
    {
        _maxMessageSize = maxMessageSize;
        _maxHeldBytes = maxHeldBytes;
    }

    /// <summary>Bytes currently charged to open groups.</summary>
    public long InFlightBytes => _inFlight;

    /// <summary>
    /// Adds one fragment. When it completes a message, <paramref name="message"/> is the pooled
    /// buffer holding it (<paramref name="length"/> bytes) and the caller must pass it to
    /// <see cref="Release"/>. Returns false when the fragment cannot come from an honest sender;
    /// the connection must then be closed. <paramref name="otherBytes"/> counts bytes the channel
    /// holds outside this reassembler against the same limit.
    /// </summary>
    public bool Add(ushort seq, ushort index, ushort count, ReadOnlySpan<byte> payload, long otherBytes, out byte[]? message, out int length)
    {
        message = null;
        length = 0;
        if (count < 2 || index >= count || payload.Length == 0)
        {
            return false;
        }

        _groups ??= new Group[MaxGroups];
        ref Group g = ref _groups[seq & Mask];
        if (g.Active && (g.Seq != seq || g.Count != count))
        {
            return false;
        }

        bool last = index == count - 1;
        int word = index >> 6;
        ulong bit = 1UL << (index & 63);
        if (g.Active && (g.Bits![word] & bit) != 0)
        {
            return true;
        }

        // Everything is checked before anything is allocated or changed.
        int fragSize = last ? g.FragSize : payload.Length;
        int lastLength = last ? payload.Length : g.LastLength;
        bool hasLast = last || g.HasLast;
        if (!last && g.FragSize != 0 && payload.Length != g.FragSize)
        {
            return false;
        }

        long charge;
        if (fragSize == 0)
        {
            charge = lastLength;
        }
        else
        {
            if (hasLast && lastLength > fragSize)
            {
                return false;
            }

            charge = (long)(count - 1) * fragSize + (hasLast ? lastLength : 1);
        }

        if (charge > _maxMessageSize || _inFlight - g.Charge + charge + otherBytes > _maxHeldBytes)
        {
            return false;
        }

        if (!g.Active)
        {
            int words = (count + 63) >> 6;
            ulong[] bits = ArrayPool<ulong>.Shared.Rent(words);
            Array.Clear(bits, 0, words);
            g = new Group { Active = true, Seq = seq, Count = count, Bits = bits };
        }

        if (fragSize == 0)
        {
            g.Buf = ArrayPool<byte>.Shared.Rent(payload.Length);
            payload.CopyTo(g.Buf);
        }
        else
        {
            if (g.FragSize == 0)
            {
                byte[] full = ArrayPool<byte>.Shared.Rent(count * fragSize);
                if (g.HasLast)
                {
                    g.Buf.AsSpan(0, g.LastLength).CopyTo(full.AsSpan((count - 1) * fragSize));
                    ArrayPool<byte>.Shared.Return(g.Buf!);
                }

                g.Buf = full;
            }

            payload.CopyTo(g.Buf.AsSpan(index * fragSize));
        }

        _inFlight += charge - g.Charge;
        g.Charge = (int)charge;
        g.FragSize = fragSize;
        g.LastLength = lastLength;
        g.HasLast = hasLast;
        g.Bits![word] |= bit;
        g.Received++;
        if (g.Received < g.Count)
        {
            return true;
        }

        message = g.Buf;
        length = g.Charge;
        _inFlight -= g.Charge;
        ArrayPool<ulong>.Shared.Return(g.Bits);
        g = default;
        return true;
    }

    /// <summary>Returns a buffer obtained from <see cref="Add"/> to the pool.</summary>
    public void Release(byte[] buffer) => ArrayPool<byte>.Shared.Return(buffer);

    /// <summary>Drops every open group.</summary>
    public void Clear()
    {
        if (_groups is null)
        {
            return;
        }

        for (int i = 0; i < MaxGroups; i++)
        {
            ref Group g = ref _groups[i];
            if (!g.Active)
            {
                continue;
            }

            ArrayPool<byte>.Shared.Return(g.Buf!);
            ArrayPool<ulong>.Shared.Return(g.Bits!);
            g = default;
        }

        _inFlight = 0;
    }
}
