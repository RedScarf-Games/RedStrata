using System;
using System.Globalization;

namespace RedStrata.Fonts;

/// <summary>The values of a CFF DICT that drawing needs.</summary>
internal struct CffDict
{
    /// <summary>Operators after the escape byte 12 are numbered from here.</summary>
    private const int Escape = 1200;
    private const int MaxOperands = 48;

    public int CharStrings;
    public int Charset;
    public int PrivateSize;
    public int PrivateOffset;
    public int Subroutines;
    public int FdArray;
    public int FdSelect;
    public int CharStringType;
    public bool IsCid;
    public Affine? Matrix;

    public static CffDict Read(ReadOnlySpan<byte> data)
    {
        // Many font dictionaries may share one private dictionary, which is then read once for each.
        if (data.Length > FontLimits.MaxDictBytes)
        {
            throw new FontFormatException("A CFF dictionary is too large.");
        }

        var dict = new CffDict { CharStringType = 2 };
        Span<double> operands = stackalloc double[MaxOperands];
        int count = 0;
        int position = 0;
        while (position < data.Length)
        {
            int b = data[position++];
            if (b <= 21)
            {
                int key = b == 12 ? Escape + BigEndian.U8(data, position++) : b;
                dict.Apply(key, operands[..count]);
                count = 0;
                continue;
            }

            double value;
            if (b == 28)
            {
                value = BigEndian.S16(data, position);
                position += 2;
            }
            else if (b == 29)
            {
                value = (int)BigEndian.U32(data, position);
                position += 4;
            }
            else if (b == 30)
            {
                value = ReadReal(data, ref position);
            }
            else if (b is >= 32 and <= 246)
            {
                value = b - 139;
            }
            else if (b is >= 247 and <= 250)
            {
                value = ((b - 247) * 256) + BigEndian.U8(data, position++) + 108;
            }
            else if (b is >= 251 and <= 254)
            {
                value = (-(b - 251) * 256) - BigEndian.U8(data, position++) - 108;
            }
            else
            {
                throw new FontFormatException("A CFF dictionary has a reserved byte.");
            }

            if (count == MaxOperands)
            {
                throw new FontFormatException("A CFF dictionary has too many operands.");
            }

            operands[count++] = value;
        }

        return dict;
    }

    /// <summary>A real number written as decimal digits, one per half byte.</summary>
    private static double ReadReal(ReadOnlySpan<byte> data, ref int position)
    {
        Span<char> text = stackalloc char[64];
        int length = 0;
        while (true)
        {
            int b = BigEndian.U8(data, position++);
            for (int shift = 4; shift >= 0; shift -= 4)
            {
                int nibble = (b >> shift) & 15;
                if (nibble == 15)
                {
                    return double.TryParse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                        ? value
                        : throw new FontFormatException("A CFF dictionary has a malformed real number.");
                }

                if (length > text.Length - 2 || nibble == 13)
                {
                    throw new FontFormatException("A CFF dictionary has a malformed real number.");
                }

                if (nibble == 12)
                {
                    text[length++] = 'E';
                    text[length++] = '-';
                }
                else
                {
                    text[length++] = "0123456789.E??-"[nibble];
                }
            }
        }
    }

    private static int Integer(ReadOnlySpan<double> operands, int fromEnd)
    {
        if (operands.Length < fromEnd)
        {
            throw new FontFormatException("A CFF dictionary operator lacks an operand.");
        }

        double value = operands[^fromEnd];
        return value is >= 0 and <= FontLimits.MaxFileBytes ? (int)value : throw new FontFormatException("A CFF offset is out of range.");
    }

    private void Apply(int key, ReadOnlySpan<double> operands)
    {
        switch (key)
        {
            case 15:
                Charset = Integer(operands, 1);
                break;
            case 17:
                CharStrings = Integer(operands, 1);
                break;
            case 18:
                PrivateSize = Integer(operands, 2);
                PrivateOffset = Integer(operands, 1);
                break;
            case 19:
                Subroutines = Integer(operands, 1);
                break;
            case Escape + 6:
                CharStringType = Integer(operands, 1);
                break;
            case Escape + 7 when operands.Length >= 6:
                Matrix = new Affine(operands[0], operands[1], operands[2], operands[3], operands[4], operands[5]);
                break;
            case Escape + 30:
                IsCid = true;
                break;
            case Escape + 36:
                FdArray = Integer(operands, 1);
                break;
            case Escape + 37:
                FdSelect = Integer(operands, 1);
                break;
        }
    }
}
