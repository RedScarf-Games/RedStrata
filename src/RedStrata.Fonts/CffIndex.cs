using System;

namespace RedStrata.Fonts;

/// <summary>A CFF INDEX: a list of byte strings inside the CFF table. Offsets are checked when an entry is read.</summary>
internal readonly struct CffIndex
{
    private readonly int _offsets;
    private readonly int _offsetSize;
    private readonly int _dataBase;

    private CffIndex(int count, int offsets, int offsetSize, int dataBase, int end)
    {
        Count = count;
        _offsets = offsets;
        _offsetSize = offsetSize;
        _dataBase = dataBase;
        End = end;
    }

    public int Count { get; }

    /// <summary>Position after the INDEX.</summary>
    public int End { get; }

    public static CffIndex Read(ReadOnlySpan<byte> cff, int position)
    {
        int count = BigEndian.U16(cff, position);
        if (count == 0)
        {
            return new CffIndex(0, 0, 1, 0, position + 2);
        }

        int offsetSize = BigEndian.U8(cff, position + 2);
        if (offsetSize is < 1 or > 4)
        {
            throw new FontFormatException("A CFF index has an invalid offset size.");
        }

        int offsets = position + 3;
        int dataBase = offsets + ((count + 1) * offsetSize) - 1;
        uint last = Offset(cff, offsets + (count * offsetSize), offsetSize);
        if (last < 1 || last > (uint)(cff.Length - dataBase))
        {
            throw BigEndian.Truncated();
        }

        return new CffIndex(count, offsets, offsetSize, dataBase, dataBase + (int)last);
    }

    /// <summary>Position and length of an entry, inside the CFF table.</summary>
    public (int Start, int Length) Entry(ReadOnlySpan<byte> cff, int index)
    {
        if ((uint)index >= (uint)Count)
        {
            throw new FontFormatException("A CFF index entry is out of range.");
        }

        uint start = Offset(cff, _offsets + (index * _offsetSize), _offsetSize);
        uint end = Offset(cff, _offsets + ((index + 1) * _offsetSize), _offsetSize);
        if (start < 1 || end < start || end > (uint)(End - _dataBase))
        {
            throw BigEndian.Truncated();
        }

        return (_dataBase + (int)start, (int)(end - start));
    }

    private static uint Offset(ReadOnlySpan<byte> cff, int position, int size)
    {
        uint value = 0;
        ReadOnlySpan<byte> bytes = BigEndian.Slice(cff, position, size);
        foreach (byte b in bytes)
        {
            value = (value << 8) | b;
        }

        return value;
    }
}
