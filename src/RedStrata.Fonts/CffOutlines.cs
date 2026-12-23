using System;

namespace RedStrata.Fonts;

/// <summary>Outlines from a 'CFF ' table (version 1), name-keyed or CID-keyed.</summary>
internal sealed class CffOutlines
{
    private const int MaxFontDicts = 256;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly CffIndex _charStrings;
    private readonly CffIndex _globalSubroutines;

    /// <summary>One entry for a name-keyed font, one per FDArray entry for a CID font.</summary>
    private readonly Part[] _parts;
    private readonly int _fdSelect;
    private readonly int _charset;
    private readonly bool _isCid;

    public CffOutlines(ReadOnlyMemory<byte> table, int unitsPerEm)
    {
        _data = table;
        ReadOnlySpan<byte> data = table.Span;
        if (BigEndian.U8(data, 0) != 1)
        {
            throw new FontFormatException("Only version 1 of the CFF table is supported.");
        }

        CffIndex names = CffIndex.Read(data, BigEndian.U8(data, 2));
        CffIndex topDicts = CffIndex.Read(data, names.End);
        CffIndex strings = CffIndex.Read(data, topDicts.End);
        _globalSubroutines = CffIndex.Read(data, strings.End);

        CffDict top = ReadDict(data, topDicts, 0);
        if (top.CharStringType != 2)
        {
            throw new FontFormatException("Only Type 2 charstrings are supported.");
        }

        if (top.CharStrings == 0)
        {
            throw new FontFormatException("The CFF table has no charstrings.");
        }

        _charStrings = CffIndex.Read(data, top.CharStrings);
        _charset = top.Charset;
        _isCid = top.IsCid;

        if (!_isCid)
        {
            _parts = [ReadPart(data, top, Scale(top.Matrix, null, unitsPerEm))];
            return;
        }

        if (top.FdArray == 0 || top.FdSelect == 0)
        {
            throw new FontFormatException("A CID-keyed font lacks FDArray or FDSelect.");
        }

        CffIndex fontDicts = CffIndex.Read(data, top.FdArray);
        if (fontDicts.Count is 0 or > MaxFontDicts)
        {
            throw new FontFormatException("A CID-keyed font has an invalid number of font dictionaries.");
        }

        _fdSelect = top.FdSelect;
        _parts = new Part[fontDicts.Count];
        for (int i = 0; i < _parts.Length; i++)
        {
            CffDict font = ReadDict(data, fontDicts, i);
            _parts[i] = ReadPart(data, font, Scale(top.Matrix, font.Matrix, unitsPerEm));
        }
    }

    public int GlyphCount => _charStrings.Count;

    public void Read(int glyph, GlyphScratch scratch)
    {
        ReadOnlySpan<byte> data = _data.Span;
        var machine = new Type2Machine(this, data, scratch);
        machine.Draw(glyph);
    }

    /// <summary>The charstring, local subroutines and transform to font units of a glyph.</summary>
    internal (int Start, int Length) CharString(ReadOnlySpan<byte> data, int glyph, out CffIndex localSubroutines, out Affine transform)
    {
        Part part = _parts[_isCid ? FontDictOf(data, glyph) : 0];
        localSubroutines = part.Subroutines;
        transform = part.Transform;
        return _charStrings.Entry(data, glyph);
    }

    internal CffIndex GlobalSubroutines => _globalSubroutines;

    /// <summary>The glyph of a character code of the standard encoding, for the old accented form of 'endchar'.</summary>
    internal int GlyphOfStandardCode(ReadOnlySpan<byte> data, int code)
    {
        int sid = StandardEncoding.Sid(code);

        // The charsets 1 and 2 are the expert ones, which have no accented letters.
        if (_isCid || sid == 0 || _charset is 1 or 2)
        {
            throw new FontFormatException("An accented glyph refers to a character the font does not have.");
        }

        int glyphs = _charStrings.Count;
        if (_charset == 0)
        {
            return sid;
        }

        int format = BigEndian.U8(data, _charset);
        int position = _charset + 1;
        for (int glyph = 1; glyph < glyphs;)
        {
            int first = BigEndian.U16(data, position);
            int left = 0;
            position += 2;
            if (format == 1)
            {
                left = BigEndian.U8(data, position++);
            }
            else if (format == 2)
            {
                left = BigEndian.U16(data, position);
                position += 2;
            }
            else if (format != 0)
            {
                break;
            }

            if (sid >= first && sid <= first + left)
            {
                return glyph + sid - first;
            }

            glyph += left + 1;
        }

        throw new FontFormatException("An accented glyph refers to a character the font does not have.");
    }

    private static CffDict ReadDict(ReadOnlySpan<byte> data, CffIndex index, int entry)
    {
        (int start, int length) = index.Entry(data, entry);
        return CffDict.Read(data.Slice(start, length));
    }

    private static Part ReadPart(ReadOnlySpan<byte> data, in CffDict dict, in Affine transform)
    {
        CffIndex subroutines = default;
        if (dict.PrivateSize > 0)
        {
            CffDict privateDict = CffDict.Read(BigEndian.Slice(data, dict.PrivateOffset, dict.PrivateSize));
            if (privateDict.Subroutines != 0)
            {
                // Counted from the start of the private dictionary.
                subroutines = CffIndex.Read(data, dict.PrivateOffset + privateDict.Subroutines);
            }
        }

        return new Part(subroutines, transform);
    }

    /// <summary>The font matrix gives em units; the outlines of the font are wanted in units of 'head'.</summary>
    private static Affine Scale(Affine? top, Affine? font, int unitsPerEm)
    {
        // Without a matrix the charstrings are taken to be in units of 'head' already, whatever their number per em.
        if (top is null && font is null)
        {
            return Affine.Identity;
        }

        Affine matrix = (top, font) switch
        {
            ({ } t, { } f) => t.After(f),
            ({ } t, null) => t,
            _ => font!.Value,
        };
        return new Affine(unitsPerEm, 0, 0, unitsPerEm, 0, 0).After(matrix);
    }

    private int FontDictOf(ReadOnlySpan<byte> data, int glyph)
    {
        int format = BigEndian.U8(data, _fdSelect);
        int found = -1;
        if (format == 0)
        {
            found = BigEndian.U8(data, _fdSelect + 1 + glyph);
        }
        else if (format == 3)
        {
            // Ranges sorted by their first glyph, closed by the number of glyphs.
            int low = 0, high = BigEndian.U16(data, _fdSelect + 1) - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                int range = _fdSelect + 3 + (middle * 3);
                if (glyph < BigEndian.U16(data, range))
                {
                    high = middle - 1;
                }
                else if (glyph >= BigEndian.U16(data, range + 3))
                {
                    low = middle + 1;
                }
                else
                {
                    found = BigEndian.U8(data, range + 2);
                    break;
                }
            }
        }

        return (uint)found < (uint)_parts.Length ? found : throw new FontFormatException("A glyph has no font dictionary.");
    }

    private readonly record struct Part(CffIndex Subroutines, Affine Transform);
}
