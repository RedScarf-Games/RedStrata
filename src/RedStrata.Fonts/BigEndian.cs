using System;
using System.Buffers.Binary;

namespace RedStrata.Fonts;

/// <summary>Bounds-checked reads of the big-endian numbers in a font. Out of range is a <see cref="FontFormatException"/>.</summary>
internal static class BigEndian
{
    public static int U8(ReadOnlySpan<byte> data, int offset)
    {
        if ((uint)offset >= (uint)data.Length)
        {
            throw Truncated();
        }

        return data[offset];
    }

    public static int U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(Slice(data, offset, 2));

    public static int S16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16BigEndian(Slice(data, offset, 2));

    public static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(Slice(data, offset, 4));

    public static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int offset, int length)
    {
        if (offset < 0 || length < 0 || length > data.Length - offset)
        {
            throw Truncated();
        }

        return data.Slice(offset, length);
    }

    public static FontFormatException Truncated() => new("The font is truncated or has an offset outside its table.");
}
