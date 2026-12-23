using System;

namespace RedStrata.Fonts;

/// <summary>The chosen 'cmap' subtable: code point to glyph index. Reads the file data and keeps no state of its own.</summary>
internal readonly struct CharacterMap
{
    /// <summary>From the start of the subtable to the end of the 'cmap' table.</summary>
    private readonly ReadOnlyMemory<byte> _data;
    private readonly int _format;
    private readonly bool _isSymbol;

    private CharacterMap(ReadOnlyMemory<byte> data, int format, bool isSymbol)
    {
        _data = data;
        _format = format;
        _isSymbol = isSymbol;
    }

    public static CharacterMap Read(ReadOnlyMemory<byte> table)
    {
        ReadOnlySpan<byte> data = table.Span;
        int count = BigEndian.U16(data, 2);
        int bestScore = 0;
        CharacterMap best = default;
        for (int i = 0; i < count; i++)
        {
            int record = 4 + (i * 8);
            int platform = BigEndian.U16(data, record);
            int encoding = BigEndian.U16(data, record + 2);
            uint offset = BigEndian.U32(data, record + 4);
            bool unicode = platform == 0 || (platform == 3 && (encoding == 1 || encoding == 10));
            bool symbol = platform == 3 && encoding == 0;
            if (!(unicode || symbol) || offset > (uint)data.Length - 2)
            {
                continue;
            }

            ReadOnlyMemory<byte> subtable = table[(int)offset..];
            int format = BigEndian.U16(subtable.Span, 0);
            int score = format switch { 12 => 5, 13 => 4, 4 => 3, 6 => 2, _ => 0 };
            if (symbol && score > 0)
            {
                score = 1;
            }

            if (score > bestScore && IsComplete(subtable.Span, format))
            {
                bestScore = score;
                best = new CharacterMap(subtable, format, symbol);
            }
        }

        return bestScore > 0 ? best : throw new FontFormatException("The font has no usable Unicode character map (cmap format 4, 6, 12 or 13).");
    }

    /// <summary>Zero if the font has no such character.</summary>
    public int Find(int codePoint)
    {
        if ((uint)codePoint > 0x10FFFF)
        {
            return 0;
        }

        int glyph = Lookup(codePoint);

        // Symbol fonts put their characters in the private use area at F000.
        return glyph == 0 && _isSymbol && codePoint < 0x100 ? Lookup(0xF000 + codePoint) : glyph;
    }

    private static bool IsComplete(ReadOnlySpan<byte> data, int format)
    {
        switch (format)
        {
            case 4:
                // The length field of large subtables overflows, so the end of the 'cmap' table is the limit.
                return data.Length >= 16 && 16 + (4L * BigEndian.U16(data, 6)) <= data.Length;
            case 6:
                return data.Length >= 10 && 10 + (2L * BigEndian.U16(data, 8)) <= data.Length;
            default:
                return data.Length >= 16 && 16 + (12L * BigEndian.U32(data, 12)) <= data.Length;
        }
    }

    private int Lookup(int codePoint)
    {
        ReadOnlySpan<byte> data = _data.Span;
        switch (_format)
        {
            case 4:
                return LookupSegments(data, codePoint);
            case 6:
            {
                int index = codePoint - BigEndian.U16(data, 6);
                return (uint)index < (uint)BigEndian.U16(data, 8) ? BigEndian.U16(data, 10 + (index * 2)) : 0;
            }

            default:
                return LookupGroups(data, codePoint);
        }
    }

    private static int LookupSegments(ReadOnlySpan<byte> data, int codePoint)
    {
        if (codePoint > 0xFFFF)
        {
            return 0;
        }

        int segments = BigEndian.U16(data, 6) / 2;
        int ends = 14;
        int starts = ends + (segments * 2) + 2;
        int deltas = starts + (segments * 2);
        int rangeOffsets = deltas + (segments * 2);

        int low = 0, high = segments;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (BigEndian.U16(data, ends + (middle * 2)) < codePoint)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low == segments)
        {
            return 0;
        }

        int start = BigEndian.U16(data, starts + (low * 2));
        if (codePoint < start)
        {
            return 0;
        }

        int delta = BigEndian.U16(data, deltas + (low * 2));
        int rangeOffset = BigEndian.U16(data, rangeOffsets + (low * 2));
        if (rangeOffset == 0)
        {
            return (codePoint + delta) & 0xFFFF;
        }

        // The range offset counts from its own place in the file.
        int address = rangeOffsets + (low * 2) + rangeOffset + ((codePoint - start) * 2);
        if (address > data.Length - 2)
        {
            return 0;
        }

        int glyph = BigEndian.U16(data, address);
        return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
    }

    /// <summary>Formats 12 and 13: sorted ranges of code points.</summary>
    private int LookupGroups(ReadOnlySpan<byte> data, int codePoint)
    {
        int low = 0, high = (int)BigEndian.U32(data, 12) - 1;
        while (low <= high)
        {
            int middle = (int)(((uint)low + (uint)high) / 2);
            int group = 16 + (middle * 12);
            if ((uint)codePoint < BigEndian.U32(data, group))
            {
                high = middle - 1;
            }
            else if ((uint)codePoint > BigEndian.U32(data, group + 4))
            {
                low = middle + 1;
            }
            else
            {
                long glyph = BigEndian.U32(data, group + 8);
                if (_format == 12)
                {
                    glyph += (uint)codePoint - BigEndian.U32(data, group);
                }

                return glyph <= 0xFFFF ? (int)glyph : 0;
            }
        }

        return 0;
    }
}
