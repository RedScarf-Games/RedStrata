using System;
using System.Runtime.CompilerServices;

namespace RedStrata.Core.Collections;

/// <summary>
/// Fixed-length array of unsigned integers stored with a configurable number of bits (1–32) per entry.
/// Entries never straddle 64-bit words, which keeps get/set branch-free. Used for palette indices.
/// </summary>
public sealed class PackedArray
{
    private readonly ulong[] _words;
    private readonly int _perWord;
    private readonly ulong _mask;

    public PackedArray(int length, int bitsPerEntry)
    {
        if (bitsPerEntry is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(bitsPerEntry));
        Length = length;
        BitsPerEntry = bitsPerEntry;
        _perWord = 64 / bitsPerEntry;
        _mask = (1UL << bitsPerEntry) - 1;
        _words = new ulong[(length + _perWord - 1) / _perWord];
    }

    public int Length { get; }
    public int BitsPerEntry { get; }
    public int MaxValue => (int)_mask;
    public ReadOnlySpan<ulong> Words => _words;
    public Span<ulong> WritableWords => _words;

    public int this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            int w = index / _perWord;
            int shift = (index - w * _perWord) * BitsPerEntry;
            return (int)((_words[w] >> shift) & _mask);
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            int w = index / _perWord;
            int shift = (index - w * _perWord) * BitsPerEntry;
            _words[w] = (_words[w] & ~(_mask << shift)) | (((ulong)(uint)value & _mask) << shift);
        }
    }

    /// <summary>Copies all entries into a wider array.</summary>
    public PackedArray Resize(int bitsPerEntry)
    {
        var result = new PackedArray(Length, bitsPerEntry);
        for (int i = 0; i < Length; i++) result[i] = this[i];
        return result;
    }

    public static int WordCount(int length, int bitsPerEntry)
    {
        int perWord = 64 / bitsPerEntry;
        return (length + perWord - 1) / perWord;
    }
}
