using System;

namespace RedStrata.Net.Transport;

/// <summary>
/// Fixed-size ring remembering which reliable fragment travelled in which packet,
/// so that a packet acknowledgement can be mapped back to message fragments.
/// Old entries are overwritten on wrap; the RTO resend path covers any lost mapping.
/// </summary>
internal sealed class SentPacketLog
{
    /// <summary>Number of remembered frames (power of two).</summary>
    public const int Capacity = 1024;

    private readonly ulong[] _packetSeq = new ulong[Capacity];
    private readonly ulong[] _msgId = new ulong[Capacity];
    private readonly int[] _frag = new int[Capacity];
    private readonly bool[] _live = new bool[Capacity];
    private int _next;
    private int _count;

    /// <summary>
    /// Records that fragment <paramref name="frag"/> of message <paramref name="msgId"/> was sent in <paramref name="packetSeq"/>.
    /// Packet numbers must not decrease from one call to the next: the lookup relies on it.
    /// </summary>
    public void Add(ulong packetSeq, ulong msgId, int frag)
    {
        _packetSeq[_next] = packetSeq;
        _msgId[_next] = msgId;
        _frag[_next] = frag;
        _live[_next] = true;
        _next = (_next + 1) & (Capacity - 1);
        if (_count < Capacity)
        {
            _count++;
        }
    }

    /// <summary>Removes one entry recorded for <paramref name="packetSeq"/>. Returns false when none remain.</summary>
    public bool TryTake(ulong packetSeq, out ulong msgId, out int frag)
    {
        // Entries are ordered by packet number from the oldest one on.
        int oldest = _next - _count;
        int low = 0;
        int high = _count;
        while (low < high)
        {
            int middle = (low + high) >> 1;
            if (_packetSeq[(oldest + middle) & (Capacity - 1)] < packetSeq)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (int n = low; n < _count; n++)
        {
            int i = (oldest + n) & (Capacity - 1);
            if (_packetSeq[i] != packetSeq)
            {
                break;
            }

            if (!_live[i])
            {
                continue;
            }

            _live[i] = false;
            msgId = _msgId[i];
            frag = _frag[i];
            return true;
        }

        msgId = 0;
        frag = 0;
        return false;
    }
}
