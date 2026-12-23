using System;
using System.Buffers.Binary;

namespace RedStrata.Replication.Session;

/// <summary>Numbers the inputs of the client and packs each one with those before it. The other side is <see cref="InputQueue"/>.</summary>
internal sealed class InputWriter
{
    /// <summary>Fits into one datagram at the smallest MTU. Fewer than eight inputs go along when they are large.</summary>
    private const int MaxPacketBytes = 500;

    private const int HeaderBytes = 10;

    private readonly byte[] _recent = new byte[SessionMessages.MaxInputsPerPacket * SessionMessages.MaxInputBytes];
    private readonly byte[] _lengths = new byte[SessionMessages.MaxInputsPerPacket];
    private readonly byte[] _packet = new byte[MaxPacketBytes];
    private int _count; // inputs without a gap up to Last

    /// <summary>Number of the newest input, or of the last skipped one.</summary>
    public ulong Last { get; private set; }

    /// <summary>Gives the next number to an input and returns its packet, valid until the next call.</summary>
    public ReadOnlySpan<byte> Next(ReadOnlySpan<byte> input)
    {
        Last++;
        int slot = Slot(Last);
        input.CopyTo(_recent.AsSpan(slot * SessionMessages.MaxInputBytes));
        _lengths[slot] = (byte)input.Length;
        _count = Math.Min(_count + 1, SessionMessages.MaxInputsPerPacket);

        int count = 0;
        int size = HeaderBytes;
        while (count < _count && size + 1 + _lengths[Slot(Last - (ulong)count)] <= MaxPacketBytes)
        {
            size += 1 + _lengths[Slot(Last - (ulong)count)];
            count++;
        }

        _packet[0] = SessionMessages.TypeInput;
        BinaryPrimitives.WriteUInt64LittleEndian(_packet.AsSpan(1), Last);
        _packet[9] = (byte)count;
        int at = HeaderBytes;
        for (int i = count - 1; i >= 0; i--)
        {
            slot = Slot(Last - (ulong)i);
            _packet[at++] = _lengths[slot];
            _recent.AsSpan(slot * SessionMessages.MaxInputBytes, _lengths[slot]).CopyTo(_packet.AsSpan(at));
            at += _lengths[slot];
        }

        return _packet.AsSpan(0, size);
    }

    /// <summary>Leaves out numbers for steps that were not made.</summary>
    public void Skip(int count)
    {
        Last += (ulong)count;
        _count = 0;
    }

    private static int Slot(ulong number) => (int)(number % SessionMessages.MaxInputsPerPacket);
}
