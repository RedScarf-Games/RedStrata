using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace RedStrata.Fonts;

/// <summary>
/// One face of an OpenType or TrueType font file. It does not change after loading, so threads may share it.
/// Outlines from 'CFF ' or 'glyf' are supported; CFF2, WOFF and bitmap-only fonts are refused. Hinting programs, kerning
/// and other shaping, and colour glyphs are ignored. A variable TrueType font gives its default instance.
/// </summary>
public sealed class FontFile
{
    private const uint CollectionTag = 0x74746366; // ttcf

    private readonly byte[] _data;
    private readonly int _directory;
    private readonly CharacterMap _characters;
    private readonly ReadOnlyMemory<byte> _advances;
    private readonly int _advanceCount;
    private readonly CffOutlines? _cff;
    private readonly TrueTypeOutlines? _trueType;

    private FontFile(byte[] data, int directory)
    {
        _data = data;
        _directory = directory;
        ReadTableDirectory();

        ReadOnlyMemory<byte> cff = Table("CFF "u8);
        ReadOnlyMemory<byte> glyf = Table("glyf"u8);
        ReadOnlyMemory<byte> loca = Table("loca"u8);
        bool hasGlyf = !loca.IsEmpty && HasTable("glyf"u8);
        if (cff.IsEmpty && !hasGlyf)
        {
            throw new FontFormatException(
                HasTable("CFF2"u8) ? "Fonts with CFF2 outlines are not supported."
                : HasTable("EBDT"u8) || HasTable("CBDT"u8) || HasTable("bdat"u8) || HasTable("sbix"u8) ? "Bitmap-only fonts are not supported."
                : "The font has no 'CFF ' or 'glyf' outlines.");
        }

        ReadOnlySpan<byte> head = Required("head"u8).Span;
        ReadOnlySpan<byte> maxp = Required("maxp"u8).Span;
        ReadOnlySpan<byte> hhea = Required("hhea"u8).Span;
        ReadOnlySpan<byte> os2 = Table("OS/2"u8).Span;

        UnitsPerEm = BigEndian.U16(head, 18);
        if (UnitsPerEm is < 16 or > 16384)
        {
            throw new FontFormatException("The font has an invalid number of units per em.");
        }

        GlyphCount = BigEndian.U16(maxp, 4);
        if (GlyphCount == 0)
        {
            throw new FontFormatException("The font has no glyphs.");
        }

        _advanceCount = BigEndian.U16(hhea, 34);
        _advances = Required("hmtx"u8);
        if (_advanceCount == 0 || _advanceCount * 4 > _advances.Length)
        {
            throw new FontFormatException("The 'hmtx' table does not match the 'hhea' table.");
        }

        _characters = CharacterMap.Read(Required("cmap"u8));

        if (!cff.IsEmpty)
        {
            _cff = new CffOutlines(cff, UnitsPerEm);
        }
        else
        {
            _trueType = new TrueTypeOutlines(glyf, loca, BigEndian.S16(head, 50) != 0, GlyphCount);
        }

        Ascender = BigEndian.S16(hhea, 4);
        Descender = BigEndian.S16(hhea, 6);
        LineGap = BigEndian.S16(hhea, 8);

        bool isBold = (BigEndian.U16(head, 44) & 1) != 0;
        if (os2.Length >= 78)
        {
            int selection = BigEndian.U16(os2, 62);
            isBold |= (selection & 0x20) != 0 || BigEndian.U16(os2, 4) >= 600;
            bool useTypographic = (selection & 0x80) != 0;
            if (useTypographic || (Ascender == 0 && Descender == 0))
            {
                Ascender = BigEndian.S16(os2, 68);
                Descender = BigEndian.S16(os2, 70);
                LineGap = BigEndian.S16(os2, 72);
            }
        }

        IsBold = isBold;
        ReadOnlySpan<byte> names = Table("name"u8).Span;
        FamilyName = ReadName(names, 16, 1);
        StyleName = ReadName(names, 17, 2);

        if (os2.Length >= 88 && BigEndian.U16(os2, 0) >= 2)
        {
            XHeight = BigEndian.S16(os2, 86);
        }

        if (XHeight <= 0)
        {
            XHeight = MeasureHeight('x');
        }
    }

    public string FamilyName { get; }

    public string StyleName { get; }

    public bool IsBold { get; }

    public int GlyphCount { get; }

    internal int UnitsPerEm { get; }

    /// <summary>In font units, up from the baseline.</summary>
    internal int Ascender { get; }

    /// <summary>In font units, usually negative.</summary>
    internal int Descender { get; }

    internal int LineGap { get; }

    /// <summary>In font units; 0 if unknown.</summary>
    internal int XHeight { get; }

    /// <summary>Reads a face of a font or of a collection. The data is copied.</summary>
    /// <exception cref="FontFormatException">The data is damaged, unsupported or too large, or has no such face.</exception>
    public static FontFile Load(ReadOnlySpan<byte> data, int faceIndex = 0)
    {
        int faces = CountFaces(data);
        if (faceIndex < 0 || faceIndex >= faces)
        {
            throw new FontFormatException($"The file has {faces} face(s); there is no face {faceIndex}.");
        }

        int directory = BigEndian.U32(data, 0) == CollectionTag ? Offset(data, BigEndian.U32(data, 12 + (faceIndex * 4))) : 0;
        return new FontFile(data.ToArray(), directory);
    }

    public static bool TryLoad(ReadOnlySpan<byte> data, [NotNullWhen(true)] out FontFile? font, out string error, int faceIndex = 0)
    {
        try
        {
            font = Load(data, faceIndex);
            error = string.Empty;
            return true;
        }
        catch (FontFormatException e)
        {
            font = null;
            error = e.Message;
            return false;
        }
    }

    /// <summary>Number of faces: more than one only for a collection.</summary>
    /// <exception cref="FontFormatException">The data is not a font file or is too large.</exception>
    public static int CountFaces(ReadOnlySpan<byte> data)
    {
        if (data.Length > FontLimits.MaxFileBytes)
        {
            throw new FontFormatException($"The font file is larger than {FontLimits.MaxFileBytes >> 20} MiB.");
        }

        uint tag = BigEndian.U32(data, 0);
        switch (tag)
        {
            case CollectionTag:
                uint faces = BigEndian.U32(data, 8);
                return faces is > 0 and <= FontLimits.MaxFaces && 12 + (faces * 4L) <= data.Length
                    ? (int)faces
                    : throw new FontFormatException("The font collection has an invalid number of faces.");
            case 0x4F54544F: // OTTO
            case 0x00010000:
            case 0x74727565: // true
                return 1;
            case 0x774F4646 or 0x774F4632: // wOFF, wOF2
                throw new FontFormatException("WOFF and WOFF2 files are not supported; use the OTF or TTF file.");
            default:
                throw new FontFormatException("This is not an OpenType or TrueType font.");
        }
    }

    public bool HasGlyph(int codePoint) => FindGlyph(codePoint) != 0;

    /// <summary>Zero if the font has no such character.</summary>
    internal int FindGlyph(int codePoint)
    {
        try
        {
            int glyph = _characters.Find(codePoint);
            return glyph < GlyphCount ? glyph : 0;
        }
        catch (FontFormatException)
        {
            return 0;
        }
    }

    /// <summary>In font units.</summary>
    internal int Advance(int glyph) => BigEndian.U16(_advances.Span, Math.Min(glyph, _advanceCount - 1) * 4);

    /// <summary>In font units. Null if 'hmtx' ends before the glyph.</summary>
    private int? LeftBearing(int glyph)
    {
        int at = glyph < _advanceCount ? (glyph * 4) + 2 : (_advanceCount * 4) + ((glyph - _advanceCount) * 2);
        return at <= _advances.Length - 2 ? BigEndian.S16(_advances.Span, at) : null;
    }

    /// <summary>Fills <see cref="GlyphScratch.Path"/> with the outline in font units. False if the glyph is damaged.</summary>
    internal bool TryReadOutline(int glyph, GlyphScratch scratch)
    {
        scratch.Path.Clear();
        try
        {
            if (_cff is not null)
            {
                _cff.Read(glyph, scratch);
            }
            else
            {
                int metrics = _trueType!.MetricsGlyph(glyph);
                _trueType.Read(glyph, metrics, LeftBearing(metrics), scratch);
            }

            return true;
        }
        catch (FontFormatException)
        {
            scratch.Path.Clear();
            return false;
        }
    }

    private static int Offset(ReadOnlySpan<byte> data, uint offset) =>
        offset < (uint)data.Length ? (int)offset : throw BigEndian.Truncated();

    private int MeasureHeight(char character)
    {
        int glyph = FindGlyph(character);
        var scratch = new GlyphScratch();
        if (glyph == 0 || !TryReadOutline(glyph, scratch))
        {
            return 0;
        }

        // Only points on the curve: control points can lie above it.
        double top = 0;
        ReadOnlySpan<double> c = scratch.Path.Coordinates;
        int i = 0;
        foreach (PathVerb verb in scratch.Path.Verbs)
        {
            i += verb switch { PathVerb.Quadratic => 4, PathVerb.Cubic => 6, _ => 2 };
            top = Math.Max(top, c[i - 1]);
        }

        return (int)Math.Min(Math.Round(top), short.MaxValue);
    }

    private void ReadTableDirectory()
    {
        uint version = BigEndian.U32(_data, _directory);
        if (version is not (0x4F54544F or 0x00010000 or 0x74727565))
        {
            throw new FontFormatException("A face of the collection is not an OpenType or TrueType font.");
        }

        int count = BigEndian.U16(_data, _directory + 4);
        if (count > FontLimits.MaxTables)
        {
            throw new FontFormatException("The font has too many tables.");
        }

        BigEndian.Slice(_data, _directory + 12, count * 16);
    }

    /// <summary>Empty if the table is absent or does not lie inside the file.</summary>
    private ReadOnlyMemory<byte> Table(ReadOnlySpan<byte> tag)
    {
        int count = BigEndian.U16(_data, _directory + 4);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = _data.AsSpan(_directory + 12 + (i * 16), 16);
            if (record.StartsWith(tag))
            {
                uint offset = BigEndian.U32(record, 8), length = BigEndian.U32(record, 12);
                return (long)offset + length <= _data.Length ? _data.AsMemory((int)offset, (int)length) : default;
            }
        }

        return default;
    }

    private bool HasTable(ReadOnlySpan<byte> tag)
    {
        int count = BigEndian.U16(_data, _directory + 4);
        for (int i = 0; i < count; i++)
        {
            if (_data.AsSpan(_directory + 12 + (i * 16), 4).SequenceEqual(tag))
            {
                return true;
            }
        }

        return false;
    }

    private ReadOnlyMemory<byte> Required(ReadOnlySpan<byte> tag)
    {
        ReadOnlyMemory<byte> table = Table(tag);
        return table.IsEmpty
            ? throw new FontFormatException($"The font lacks the '{Encoding.ASCII.GetString(tag)}' table or it is cut off.")
            : table;
    }

    /// <summary>The preferred name, or else the basic one; empty if the font has neither in a readable encoding.</summary>
    private static string ReadName(ReadOnlySpan<byte> names, int preferred, int basic)
    {
        string result = string.Empty;
        int bestScore = 0;
        if (names.Length < 6)
        {
            return result;
        }

        int count = BigEndian.U16(names, 2);
        int storage = BigEndian.U16(names, 4);
        for (int i = 0; i < count && 6 + ((i + 1) * 12) <= names.Length; i++)
        {
            ReadOnlySpan<byte> record = names.Slice(6 + (i * 12), 12);
            int platform = BigEndian.U16(record, 0), language = BigEndian.U16(record, 4), id = BigEndian.U16(record, 6);
            int length = BigEndian.U16(record, 8), start = storage + BigEndian.U16(record, 10);
            bool wide = platform is 0 or 3;
            if ((id != preferred && id != basic) || !(wide || platform == 1) || start + length > names.Length)
            {
                continue;
            }

            // English Windows names first, then any Unicode name, then Macintosh.
            int score = (id == preferred ? 8 : 0) + (platform == 3 && language == 0x409 ? 3 : wide ? 2 : 1);
            if (score > bestScore)
            {
                bestScore = score;
                Encoding encoding = wide ? Encoding.BigEndianUnicode : Encoding.Latin1;
                result = encoding.GetString(names.Slice(start, Math.Min(length, FontLimits.MaxNameLength * (wide ? 2 : 1))));
            }
        }

        return result;
    }
}
