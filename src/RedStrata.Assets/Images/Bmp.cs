using System;
using System.Buffers.Binary;
using System.IO;

namespace RedStrata.Assets.Images;

/// <summary>Writer of uncompressed 24-bit BMP files.</summary>
public static class Bmp
{
    private const int HeaderSize = 54;

    /// <summary>Writes RGBA8 pixels, top row first, as a 24-bit BMP. Alpha is dropped.</summary>
    public static void Write(Stream output, int width, int height, ReadOnlySpan<byte> rgba)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if ((Int128)width * height * 4 != rgba.Length)
        {
            throw new ArgumentException($"{width} x {height} pixels need 4 bytes each, but {rgba.Length} bytes were given.", nameof(rgba));
        }

        // The size check above keeps width * 4 and height within an int.
        int stride = (int)((width * 3L + 3) & ~3L); // Rows are padded to 4 bytes.
        long size = HeaderSize + (long)stride * height;
        if (size > Array.MaxLength)
        {
            throw new ArgumentException($"A {width} x {height} image is too large for a BMP file.", nameof(rgba));
        }

        byte[] file = new byte[size];
        Span<byte> header = file.AsSpan(0, HeaderSize);
        "BM"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[2..], file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[10..], HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(header[14..], 40); // Size of the info header.
        BinaryPrimitives.WriteInt32LittleEndian(header[18..], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[22..], height); // Positive: the bottom row comes first.
        BinaryPrimitives.WriteInt16LittleEndian(header[26..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[28..], 24);
        BinaryPrimitives.WriteInt32LittleEndian(header[34..], file.Length - HeaderSize);
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> from = rgba.Slice(y * width * 4, width * 4);
            Span<byte> to = file.AsSpan(HeaderSize + (height - 1 - y) * stride, stride);
            for (int x = 0; x < width; x++)
            {
                to[x * 3] = from[x * 4 + 2];
                to[x * 3 + 1] = from[x * 4 + 1];
                to[x * 3 + 2] = from[x * 4];
            }
        }

        output.Write(file);
    }
}
