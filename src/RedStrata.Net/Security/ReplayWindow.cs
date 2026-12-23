using System;

namespace RedStrata.Net.Security;

/// <summary>Outcome of checking a sequence number against a <see cref="ReplayWindow"/>.</summary>
public enum ReplayResult : byte
{
    /// <summary>New sequence number; now recorded.</summary>
    Accepted = 0,
    /// <summary>Already seen inside the window.</summary>
    Duplicate = 1,
    /// <summary>Older than the window span; cannot be verified as fresh.</summary>
    TooOld = 2,
}

/// <summary>
/// Sliding 1024-entry replay window over 64-bit sequence numbers. Not thread-safe; owned by one connection.
/// </summary>
public sealed class ReplayWindow
{
    /// <summary>Window size in sequence numbers.</summary>
    public const int Size = 1024;

    private const int Words = Size / 64;
    private readonly ulong[] _bits = new ulong[Words];
    private ulong _highest;
    private bool _any;

    /// <summary>Highest sequence number accepted so far (meaningful when any were accepted).</summary>
    public ulong Highest => _highest;

    /// <summary>Checks <paramref name="sequence"/> and, when fresh, records it.</summary>
    public ReplayResult Check(ulong sequence)
    {
        if (!_any)
        {
            _any = true;
            _highest = sequence;
            _bits[0] = 1;
            return ReplayResult.Accepted;
        }

        if (sequence > _highest)
        {
            ulong shift = sequence - _highest;
            Advance(shift);
            _highest = sequence;
            _bits[0] |= 1UL;
            return ReplayResult.Accepted;
        }

        ulong offset = _highest - sequence;
        if (offset >= Size)
        {
            return ReplayResult.TooOld;
        }

        int index = (int)offset;
        int word = index >> 6;
        ulong mask = 1UL << (index & 63);
        if ((_bits[word] & mask) != 0)
        {
            return ReplayResult.Duplicate;
        }
        _bits[word] |= mask;
        return ReplayResult.Accepted;
    }

    /// <summary>Clears all history.</summary>
    public void Reset()
    {
        Array.Clear(_bits);
        _highest = 0;
        _any = false;
    }

    // Moves every recorded bit up by 'shift' positions (towards older-to-newer offsets).
    private void Advance(ulong shift)
    {
        if (shift >= Size)
        {
            Array.Clear(_bits);
            return;
        }

        int wordShift = (int)(shift >> 6);
        int bitShift = (int)(shift & 63);

        for (int i = Words - 1; i >= 0; i--)
        {
            ulong value = 0;
            int src = i - wordShift;
            if (src >= 0)
            {
                value = _bits[src] << bitShift;
                if (bitShift != 0 && src - 1 >= 0)
                {
                    value |= _bits[src - 1] >> (64 - bitShift);
                }
            }
            _bits[i] = value;
        }
    }
}
