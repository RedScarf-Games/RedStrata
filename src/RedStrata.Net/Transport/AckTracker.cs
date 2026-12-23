using System;

namespace RedStrata.Net.Transport;

/// <summary>
/// Tracks received packet sequences and produces the ack / ack-bitfield pair.
/// Bit i of the bitfield (0-based) means sequence (Highest - (i + 1)) was received.
/// </summary>
public struct AckTracker
{
    private ulong _highest;
    private uint _bits;
    private bool _any;

    /// <summary>Highest sequence recorded so far (0 when none).</summary>
    public readonly ulong Highest => _highest;

    /// <summary>True once at least one sequence has been recorded.</summary>
    public readonly bool HasAny => _any;

    /// <summary>Low 32 bits of the highest sequence, as sent on the wire.</summary>
    public readonly uint Ack => (uint)_highest;

    /// <summary>Bitfield of the 32 sequences preceding the highest.</summary>
    public readonly uint AckBits => _bits;

    /// <summary>
    /// Records a received sequence. Returns false if it was already recorded
    /// or is too old to track (more than 32 behind the highest).
    /// </summary>
    public bool Record(ulong seq)
    {
        if (!_any)
        {
            _any = true;
            _highest = seq;
            _bits = 0;
            return true;
        }
        if (seq > _highest)
        {
            ulong shift = seq - _highest;
            if (shift >= 33) _bits = 0;
            else
            {
                // Old highest becomes bit (shift - 1); older bits move up by shift.
                uint oldHighestBit = 1u << (int)(shift - 1);
                _bits = (shift >= 32 ? 0u : _bits << (int)shift) | oldHighestBit;
            }
            _highest = seq;
            return true;
        }
        if (seq == _highest) return false;
        ulong back = _highest - seq;
        if (back > 32) return false;
        uint bit = 1u << (int)(back - 1);
        if ((_bits & bit) != 0) return false;
        _bits |= bit;
        return true;
    }

    /// <summary>True when <paramref name="seq"/> has already been recorded (or is too old to know).</summary>
    public readonly bool Contains(ulong seq)
    {
        if (!_any) return false;
        if (seq == _highest) return true;
        if (seq > _highest) return false;
        ulong back = _highest - seq;
        if (back > 32) return true;
        return (_bits & (1u << (int)(back - 1))) != 0;
    }
}
