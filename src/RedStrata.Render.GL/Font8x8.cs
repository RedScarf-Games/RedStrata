using System;

namespace RedStrata.Render.GL;

/// <summary>
/// Original 8x8 bitmap font for printable ASCII 32..126, Russian with Ё and ё, and « » — – … № °. Each glyph is 8 rows
/// of one byte; bit 7 is the leftmost pixel. Unknown characters map to '?'.
/// </summary>
public static class Font8x8
{
    /// <summary>Number of glyphs.</summary>
    public const int GlyphCount = 168;

    /// <summary>Bytes per glyph (one per row).</summary>
    public const int GlyphBytes = 8;

    private const int AsciiCount = 95;
    private const int RussianCount = 64;
    private const int FirstAfterRussian = AsciiCount + RussianCount;

    private static readonly byte[] Table = Build();

    /// <summary>All glyph rows, GlyphCount × GlyphBytes bytes, in the order of <see cref="Index"/>.</summary>
    public static ReadOnlySpan<byte> Data => Table;

    /// <summary>Returns the 8 row bytes for a character ('?' for unknown characters).</summary>
    public static ReadOnlySpan<byte> Glyph(char c) => Table.AsSpan(Index(c) * GlyphBytes, GlyphBytes);

    /// <summary>
    /// Glyph index for a character, using '?' for unknown characters: ASCII from 32, then А to я, then the others.
    /// </summary>
    public static int Index(char c)
    {
        int ascii = c - 32;
        if (ascii >= 0 && ascii < AsciiCount)
        {
            return ascii;
        }

        int russian = c - 'А';
        if (russian >= 0 && russian < RussianCount)
        {
            return AsciiCount + russian;
        }

        return c switch
        {
            'Ё' => FirstAfterRussian,
            'ё' => FirstAfterRussian + 1,
            '«' => FirstAfterRussian + 2,
            '»' => FirstAfterRussian + 3,
            '—' => FirstAfterRussian + 4,
            '–' => FirstAfterRussian + 5,
            '…' => FirstAfterRussian + 6,
            '№' => FirstAfterRussian + 7,
            '°' => FirstAfterRussian + 8,
            _ => '?' - 32,
        };
    }

    private static byte[] Build()
    {
        byte[] table = new byte[GlyphCount * GlyphBytes];
        int g = 0;
        AddAll(table, Font8x8Art1.Glyphs, ref g);
        AddAll(table, Font8x8Art2.Glyphs, ref g);
        AddAll(table, Font8x8Art3.Glyphs, ref g);
        AddAll(table, Font8x8Cyrillic.Glyphs, ref g);
        if (g != GlyphCount)
        {
            throw new InvalidOperationException("Font8x8 must define exactly " + GlyphCount + " glyphs.");
        }

        return table;
    }

    private static void AddAll(byte[] table, string[] art, ref int g)
    {
        for (int a = 0; a < art.Length; a++, g++)
        {
            if (art[a][0] == '=')
            {
                table.AsSpan(Index(art[a][1]) * GlyphBytes, GlyphBytes).CopyTo(table.AsSpan(g * GlyphBytes));
                continue;
            }

            string[] rows = art[a].Split('|');
            if (rows.Length != GlyphBytes)
            {
                throw new InvalidOperationException("Font8x8 glyph " + g + " must have 8 rows.");
            }

            for (int y = 0; y < GlyphBytes; y++)
            {
                string row = rows[y];
                if (row.Length != 8)
                {
                    throw new InvalidOperationException("Font8x8 glyph " + g + " row " + y + " must be 8 wide.");
                }

                int bits = 0;
                for (int x = 0; x < 8; x++)
                {
                    if (row[x] == '#')
                    {
                        bits |= 0x80 >> x;
                    }
                }

                table[g * GlyphBytes + y] = (byte)bits;
            }
        }
    }
}
