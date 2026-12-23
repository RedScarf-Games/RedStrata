using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace RedStrata.Fonts.Tests;

/// <summary>Big-endian byte builder.</summary>
internal sealed class Bytes
{
    private readonly List<byte> _data = new();

    public int Length => _data.Count;

    public Bytes U8(params int[] values)
    {
        foreach (int v in values)
        {
            _data.Add((byte)v);
        }

        return this;
    }

    public Bytes U16(params int[] values)
    {
        foreach (int v in values)
        {
            U8(v >> 8, v);
        }

        return this;
    }

    public Bytes U32(params long[] values)
    {
        foreach (long v in values)
        {
            U16((int)(v >> 16), (int)v);
        }

        return this;
    }

    public Bytes Raw(IEnumerable<byte> bytes)
    {
        _data.AddRange(bytes);
        return this;
    }

    public byte[] ToArray() => _data.ToArray();
}

/// <summary>Small fonts built in code, 1000 units per em. Character 'A' is glyph 1, 'B' glyph 2 and so on.</summary>
internal static class SyntheticFonts
{
    public const int Ascender = 800;
    public const int Descender = -200;
    public const int LineGap = 90;
    public const int Advance = 650;
    public const int Smiley = 0x1F600;

    // Glyphs of the CFF font.
    public const int Box = 'A';
    public const int ShiftedBox = 'B';
    public const int Hole = 'C';
    public const int Curve = 'D';
    public const int BySubroutines = 'E';
    public const int Accented = 'F';
    public const int Flex = 'G';
    public const int FlexAsCurves = 'H';
    public const int Recursive = 'I';
    public const int Exponential = 'J';
    public const int LowBox = 'x';

    // Glyphs of the TrueType font, after 'A' = square.
    public const int Composite = 'B';
    public const int Parabola = 'C';
    public const int SelfReference = 'D';
    public const int ManyComponents = 'E';
    public const int HugeContourCount = 'F';

    /// <summary>A charstring number.</summary>
    private static IEnumerable<byte> N(int value) => [28, (byte)(value >> 8), (byte)value];

    internal static byte[] CharString(params object[] parts)
    {
        var result = new List<byte>();
        foreach (object part in parts)
        {
            if (part is int number)
            {
                result.AddRange(N(number));
            }
            else
            {
                result.AddRange((byte[])part);
            }
        }

        return result.ToArray();
    }

    private static readonly byte[] RMove = [21], HLine = [6], RLine = [5], RRCurve = [8], End = [14], Return = [11],
        Call = [10], CallGlobal = [29], Flex1 = [12, 35];

    private static byte[] Rectangle(int x, int y, int width, int height) =>
        CharString(x, y, RMove, width, height, -width, HLine, End);

    public static byte[] Cff(bool cid = false, int unitsPerEm = 1000)
    {
        // Local subroutine numbers are biased by 107.
        byte[][] local =
        [
            CharString(500, 700, -500, HLine, Return),
            CharString(-106, Call, Return), // Calls itself.
            CharString(Fan(3).Append(Return).ToArray()),
            CharString(Fan(4).Append(Return).ToArray()),
            CharString(Fan(5).Append(Return).ToArray()),
            CharString(Fan(6).Append(Return).ToArray()),
            CharString(Fan(7).Append(Return).ToArray()),
            CharString(Fan(8).Append(Return).ToArray()),
            CharString(1, 1, RLine, Return),
        ];
        byte[][] global = [CharString(100, 0, RMove, Return)];

        byte[][] glyphs =
        [
            CharString(End),
            Rectangle(100, 0, 500, 700),
            Rectangle(105, -200, 500, 700),
            CharString(100, 0, RMove, 500, 700, -500, HLine, 100, -600, RMove, 0, 500, 300, 0, 0, -500, RLine, End),
            // The first number is a glyph width, which has to be skipped.
            CharString(123, 0, 0, RMove, 600, HLine, 0, 331, -269, 269, -331, 0, RRCurve, End),
            CharString(-107, CallGlobal, -107, Call, End),
            CharString(0, 100, 32, 34, End),
            CharString(0, 0, RMove, 100, 50, 100, 60, 100, 0, 100, 0, 100, -60, 100, -50, 50, Flex1, End),
            CharString(0, 0, RMove, 100, 50, 100, 60, 100, 0, RRCurve, 100, 0, 100, -60, 100, -50, RRCurve, End),
            CharString(0, 0, RMove, -106, Call, End),
            CharString(0, 0, RMove, -105, Call, End),
            Rectangle(0, 0, 400, 500),
        ];

        return Sfnt("OTTO", ("CFF ", CffTable(glyphs, local, global, cid)), glyphs.Length, Characters(10, LowBox, 11), new(unitsPerEm));

        // Ten calls of the next subroutine: 10 to the power of the depth.
        static IEnumerable<object> Fan(int next) => Enumerable.Range(0, 10).SelectMany(_ => new object[] { next - 107, Call });
    }

    /// <summary>'A' onwards are the given charstrings, after an empty glyph 0.</summary>
    public static byte[] CffOf(params byte[][] glyphs)
    {
        byte[][] all = [CharString(End), .. glyphs];
        return Sfnt("OTTO", ("CFF ", CffTable(all, [CharString(Return)], [CharString(Return)], cid: false)), all.Length,
            Characters(glyphs.Length), new());
    }

    /// <summary>
    /// A CID-keyed font whose font dictionaries take their private dictionaries from the given area, so that several can
    /// share one. 'A' onwards are the given charstrings.
    /// </summary>
    public static byte[] CidOf(byte[][] glyphs, byte[] area, (int Offset, int Size)[] dictionaries, byte[] fdSelect)
    {
        byte[][] all = [CharString(End), .. glyphs];
        byte[] header = [1, 0, 4, 4], names = Index("S"u8.ToArray()), strings = Index(), globals = Index();
        byte[] charStrings = Index(all);
        byte[] Top(int chars, int fdArray, int select) =>
            [.. Entry(1230, 0, 0, 0), .. Entry(17, chars), .. Entry(1236, fdArray), .. Entry(1237, select)];

        int charsAt = header.Length + names.Length + Index(Top(0, 0, 0)).Length + strings.Length + globals.Length;
        int areaAt = charsAt + charStrings.Length;
        int fdArrayAt = areaAt + area.Length;
        byte[] fdArray = Index(dictionaries.Select(d => Entry(18, d.Size, areaAt + d.Offset)).ToArray());
        byte[] table =
        [
            .. header, .. names, .. Index(Top(charsAt, fdArrayAt, fdArrayAt + fdArray.Length)), .. strings, .. globals,
            .. charStrings, .. area, .. fdArray, .. fdSelect,
        ];
        return Sfnt("OTTO", ("CFF ", table), all.Length, Characters(glyphs.Length), new());
    }

    /// <summary>A private dictionary of six bytes followed by its local subroutines.</summary>
    public static byte[] PrivateWithSubroutines(params byte[][] local) => [.. Entry(19, 6), .. Index(local)];

    /// <param name="squareShift">Added to the left side bearing of 'A', which is otherwise the left edge of the glyph.</param>
    /// <param name="compositeShift">The same for 'B'.</param>
    /// <param name="metricsCount">Glyphs with a full 'hmtx' entry; the others have only the left side bearing.</param>
    /// <param name="partMetrics">Marks the first part of 'B' as the one whose metrics 'B' uses.</param>
    public static byte[] TrueType(int squareShift = 0, int compositeShift = 0, int metricsCount = 1, bool partMetrics = false)
    {
        // Square 100..600 x 0..500, all points on the curve.
        byte[] square = new Bytes().U16(1, 100, 0, 600, 500, 3, 0).U8(1, 1, 1, 1)
            .U16(100, 0, 500, 0).U16(0, 500, 0, -500).ToArray();

        // Component: the square as it is, then half size moved up and right.
        byte[] composite = new Bytes().U16(-1, 100, 0, 1000, 850)
            .U16(partMetrics ? 0x223 : 0x23, 1, 0, 0)
            .U16(0x0B, 1, 700, 600, 0x2000).ToArray();

        // A line along the bottom and one quadratic curve above it.
        byte[] parabola = new Bytes().U16(1, 0, 0, 600, 300, 2, 0).U8(1, 1, 0)
            .U16(0, 600, -300).U16(0, 0, 600).ToArray();

        byte[] self = new Bytes().U16(-1, 0, 0, 0, 0).U16(3, 4, 10, 10).ToArray();

        var many = new Bytes().U16(-1, 0, 0, 0, 0);
        for (int i = 0; i < 300; i++)
        {
            many.U16(i < 299 ? 0x23 : 0x03, 1, i, 0);
        }

        byte[] huge = new Bytes().U16(30000, 0, 0, 1, 1, 65535).ToArray();

        byte[][] glyphs = [[], square, composite, parabola, self, many.ToArray(), huge];
        return Glyf(glyphs, [0, squareShift, compositeShift], metricsCount, null);
    }

    /// <summary>'A' onwards are the given 'glyf' entries, after an empty glyph 0.</summary>
    public static byte[] TrueTypeOf(params byte[][] glyphs) => Glyf([[], .. glyphs], [], 1, null);

    /// <summary>The outlines of <see cref="TrueType"/> behind another character map.</summary>
    public static byte[] TrueTypeWithMap(byte[] subtable)
    {
        byte[] square = new Bytes().U16(1, 100, 0, 600, 500, 3, 0).U8(1, 1, 1, 1).U16(100, 0, 500, 0).U16(0, 500, 0, -500).ToArray();
        byte[] tall = new Bytes().U16(1, 100, 0, 600, 700, 3, 0).U8(1, 1, 1, 1).U16(100, 0, 500, 0).U16(0, 700, 0, -700).ToArray();
        byte[] cmap = new Bytes().U16(0, 1).U16(3, 1).U32(12).Raw(subtable).ToArray();
        return Glyf([[], square, tall], [], 1, cmap);
    }

    private static byte[] Glyf(byte[][] glyphs, int[] shifts, int metricsCount, byte[]? cmap)
    {
        int[] bearings = glyphs.Select((g, i) => (g.Length == 0 ? 0 : BinaryPrimitives.ReadInt16BigEndian(g.AsSpan(2)))
            + (i < shifts.Length ? shifts[i] : 0)).ToArray();
        var glyf = new Bytes();
        var loca = new Bytes();
        foreach (byte[] glyph in glyphs)
        {
            loca.U32(glyf.Length);
            glyf.Raw(glyph);
            if ((glyf.Length & 1) != 0)
            {
                glyf.U8(0);
            }
        }

        loca.U32(glyf.Length);
        return Sfnt("\0\u0001\0\0", ("glyf", glyf.ToArray()), glyphs.Length, Characters(glyphs.Length - 1),
            new(Bearings: bearings, MetricsCount: metricsCount, Cmap: cmap), ("loca", loca.ToArray()));
    }

    /// <summary>A collection of the two fonts; table offsets count from the start of the file.</summary>
    public static byte[] Collection()
    {
        byte[][] fonts = [TrueType(), Cff()];
        var header = new Bytes().Raw("ttcf"u8.ToArray()).U32(0x00010000, fonts.Length);
        int position = 12 + (4 * fonts.Length);
        foreach (byte[] font in fonts)
        {
            header.U32(position);
            position += font.Length;
        }

        foreach (byte[] font in fonts)
        {
            byte[] moved = (byte[])font.Clone();
            int tables = BinaryPrimitives.ReadUInt16BigEndian(moved.AsSpan(4));
            for (int i = 0; i < tables; i++)
            {
                Span<byte> offset = moved.AsSpan(12 + (i * 16) + 8, 4);
                BinaryPrimitives.WriteUInt32BigEndian(offset, BinaryPrimitives.ReadUInt32BigEndian(offset) + (uint)header.Length);
            }

            header.Raw(moved);
        }

        return header.ToArray();
    }

    /// <summary>'A' onwards map to glyphs 1 to <paramref name="letters"/>, plus one more character and the smiley.</summary>
    private static (int CodePoint, int Glyph)[] Characters(int letters, int extra = 0, int extraGlyph = 0)
    {
        var result = Enumerable.Range(0, letters).Select(i => ('A' + i, i + 1)).ToList();
        if (extra != 0)
        {
            result.Add((extra, extraGlyph));
        }

        result.Add((Smiley, 1));
        return result.ToArray();
    }

    private sealed record Options(int UnitsPerEm = 1000, int[]? Bearings = null, int MetricsCount = 1, byte[]? Cmap = null);

    private static byte[] Sfnt(string version, (string Tag, byte[] Data) outlines, int glyphs, (int CodePoint, int Glyph)[] characters,
        Options options, params (string Tag, byte[] Data)[] more)
    {
        var head = new byte[54];
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(18), (ushort)options.UnitsPerEm);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(50), 1); // Long 'loca'.

        byte[] hhea = new Bytes().U32(0x00010000).U16(Ascender, Descender, LineGap).Raw(new byte[24]).U16(options.MetricsCount).ToArray();
        byte[] maxp = new Bytes().U32(0x00005000).U16(glyphs).ToArray();
        var hmtx = new Bytes();
        for (int i = 0; i < glyphs; i++)
        {
            if (i < options.MetricsCount)
            {
                hmtx.U16(Advance);
            }

            hmtx.U16(options.Bearings?[i] ?? 0);
        }

        // Format 4 for the basic plane, format 12 for everything.
        var basic = characters.Where(c => c.CodePoint <= 0xFFFF).OrderBy(c => c.CodePoint).Append((CodePoint: 0xFFFF, Glyph: 0)).ToArray();
        int segments = basic.Length;
        var format4 = new Bytes().U16(4, 16 + (segments * 8), 0, segments * 2, 0, 0, 0)
            .U16(basic.Select(c => c.CodePoint).ToArray()).U16(0)
            .U16(basic.Select(c => c.CodePoint).ToArray())
            .U16(basic.Select(c => c.Glyph - c.CodePoint).ToArray())
            .U16(new int[segments]);
        var all = characters.OrderBy(c => c.CodePoint).ToArray();
        var format12 = new Bytes().U16(12, 0).U32(16 + (all.Length * 12), 0, all.Length);
        foreach ((int codePoint, int glyph) in all)
        {
            format12.U32(codePoint, codePoint, glyph);
        }

        byte[] cmap = new Bytes().U16(0, 2).U16(3, 1).U32(20).U16(3, 10).U32(20 + format4.Length)
            .Raw(format4.ToArray()).Raw(format12.ToArray()).ToArray();

        var tables = new List<(string Tag, byte[] Data)>
        {
            ("cmap", options.Cmap ?? cmap), ("head", head), ("hhea", hhea), ("hmtx", hmtx.ToArray()), ("maxp", maxp),
            ("name", Names("Synthetic", "Regular")), outlines,
        };
        tables.AddRange(more);

        var header = new Bytes().Raw(Encoding.Latin1.GetBytes(version)).U16(tables.Count, 0, 0, 0);
        var body = new Bytes();
        int start = 12 + (tables.Count * 16);
        foreach ((string tag, byte[] data) in tables)
        {
            header.Raw(Encoding.Latin1.GetBytes(tag)).U32(0, start + body.Length, data.Length);
            body.Raw(data);
            while ((body.Length & 3) != 0)
            {
                body.U8(0);
            }
        }

        return header.Raw(body.ToArray()).ToArray();
    }

    private static byte[] Names(string family, string style)
    {
        byte[] first = Encoding.BigEndianUnicode.GetBytes(family), second = Encoding.BigEndianUnicode.GetBytes(style);
        return new Bytes().U16(0, 2, 6 + 24)
            .U16(3, 1, 0x409, 1, first.Length, 0)
            .U16(3, 1, 0x409, 2, second.Length, first.Length)
            .Raw(first).Raw(second).ToArray();
    }

    private static byte[] Index(params byte[][] entries)
    {
        var result = new Bytes().U16(entries.Length);
        if (entries.Length == 0)
        {
            return result.ToArray();
        }

        result.U8(4);
        int offset = 1;
        result.U32(offset);
        foreach (byte[] entry in entries)
        {
            offset += entry.Length;
            result.U32(offset);
        }

        foreach (byte[] entry in entries)
        {
            result.Raw(entry);
        }

        return result.ToArray();
    }

    /// <summary>A DICT entry with five-byte numbers, so that sizes do not depend on the values.</summary>
    private static byte[] Entry(int operation, params int[] values)
    {
        var result = new Bytes();
        foreach (int v in values)
        {
            result.U8(29).U32(v);
        }

        return (operation >= 1200 ? result.U8(12, operation - 1200) : result.U8(operation)).ToArray();
    }

    private static byte[] CffTable(byte[][] glyphs, byte[][] local, byte[][] global, bool cid)
    {
        byte[] header = [1, 0, 4, 4];
        byte[] names = Index("S"u8.ToArray());
        byte[] strings = Index();
        byte[] globals = Index(global);
        byte[] charStrings = Index(glyphs);
        byte[] privateDict = Entry(19, 6); // Local subroutines follow the six bytes of this entry.
        byte[] locals = Index(local);

        byte[] Top(int chars, int privateAt, int fdArray, int fdSelect) => cid
            ? [.. Entry(1230, 0, 0, 0), .. Entry(17, chars), .. Entry(1236, fdArray), .. Entry(1237, fdSelect)]
            : [.. Entry(17, chars), .. Entry(18, privateDict.Length, privateAt)];

        int charsAt = header.Length + names.Length + Index(Top(0, 0, 0, 0)).Length + strings.Length + globals.Length;
        int privateAt = charsAt + charStrings.Length;
        int fdArrayAt = privateAt + privateDict.Length + locals.Length;
        byte[] fdArray = cid ? Index(Entry(18, privateDict.Length, privateAt)) : [];
        int fdSelectAt = fdArrayAt + fdArray.Length;
        byte[] fdSelect = cid ? new Bytes().U8(3).U16(1, 0).U8(0).U16(glyphs.Length).ToArray() : [];

        return
        [
            .. header, .. names, .. Index(Top(charsAt, privateAt, fdArrayAt, fdSelectAt)), .. strings, .. globals,
            .. charStrings, .. privateDict, .. locals, .. fdArray, .. fdSelect,
        ];
    }
}
