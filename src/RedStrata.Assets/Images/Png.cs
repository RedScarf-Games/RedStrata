using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RedStrata.Assets.Images;

/// <summary>
/// Minimal PNG codec for RGBA8. <see cref="Decode"/> supports color types 0, 2, 3, 4, 6 with bit depth 8 or 16,
/// non-interlaced images, all five scanline filters, PLTE and tRNS. Adam7 interlacing and sub-byte depths
/// throw <see cref="NotSupportedException"/>; damaged files throw <see cref="InvalidDataException"/>.
/// </summary>
public static class Png
{
    private const int MaxDimension = 16384;
    /// <summary>No deflate stream expands by more than this.</summary>
    private const long MaxInflateRatio = 1032;
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Largest image <see cref="Decode"/> accepts unless told otherwise: 64 M pixels (8192 x 8192), 256 MB of output.
    /// </summary>
    public const long DefaultMaxPixels = 64L * 1024 * 1024;

    /// <summary>Bytes needed by <see cref="TryReadSize"/>.</summary>
    public const int HeaderBytes = 24;

    /// <summary>
    /// Reads the image size without decoding. False when the header is not the first chunk or the size is beyond the
    /// limits of the decoder; the file can still be decodable in the first case.
    /// </summary>
    public static bool TryReadSize(ReadOnlySpan<byte> png, out int width, out int height)
    {
        width = height = 0;
        if (png.Length < HeaderBytes || !png[..8].SequenceEqual(Signature) || !png.Slice(12, 4).SequenceEqual("IHDR"u8)) return false;
        uint w = BinaryPrimitives.ReadUInt32BigEndian(png[16..]);
        uint h = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
        if (w is 0 or > MaxDimension || h is 0 or > MaxDimension) return false;
        (width, height) = ((int)w, (int)h);
        return true;
    }

    /// <summary>
    /// Decodes a whole PNG file into a one-layer image. Besides the image it allocates a copy of the compressed data and
    /// a few rows.
    /// </summary>
    /// <param name="png">The whole file.</param>
    /// <param name="maxPixels">Largest width times height accepted; checked from the header before the image is allocated.</param>
    /// <exception cref="InvalidDataException">The file is damaged or the image is larger than allowed.</exception>
    public static RgbaImage Decode(ReadOnlySpan<byte> png, long maxPixels = DefaultMaxPixels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPixels, 1);
        if (png.Length < 8 || !png[..8].SequenceEqual(Signature))
        {
            throw new InvalidDataException("Not a PNG file (bad signature).");
        }

        int pos = 8;
        int width = 0, height = 0, depth = 0, colorType = -1;
        byte[]? palette = null;
        byte[]? trns = null;
        long idatLength = 0;
        int firstIdat = -1;
        bool sawHeader = false, sawEnd = false;

        while (png.Length - pos >= 8)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png[pos..]);
            string type = Encoding.ASCII.GetString(png.Slice(pos + 4, 4));
            if (length > int.MaxValue || length > png.Length - pos - 12L)
            {
                throw new InvalidDataException($"PNG chunk '{type}' exceeds file size.");
            }
            ReadOnlySpan<byte> data = png.Slice(pos + 8, (int)length);
            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(png[(pos + 8 + (int)length)..]);
            uint actualCrc = Crc32.Compute(png.Slice(pos + 4, 4 + (int)length));
            if (storedCrc != actualCrc)
            {
                throw new InvalidDataException($"PNG chunk '{type}' has a bad CRC.");
            }
            pos += 12 + (int)length;

            switch (type)
            {
                case "IHDR":
                    if (sawHeader || data.Length != 13)
                    {
                        throw new InvalidDataException("Malformed IHDR chunk.");
                    }
                    sawHeader = true;
                    width = (int)BinaryPrimitives.ReadUInt32BigEndian(data);
                    height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                    depth = data[8];
                    colorType = data[9];
                    if (data[10] != 0 || data[11] != 0)
                    {
                        throw new InvalidDataException("Unknown PNG compression or filter method.");
                    }
                    if (data[12] != 0)
                    {
                        throw new NotSupportedException("Interlaced (Adam7) PNG files are not supported.");
                    }
                    if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension)
                    {
                        throw new InvalidDataException($"PNG dimensions {width}x{height} out of range.");
                    }
                    if ((long)width * height > maxPixels)
                    {
                        throw new InvalidDataException($"PNG image {width}x{height} is larger than the limit of {maxPixels} pixels.");
                    }
                    break;
                case "PLTE":
                    if (!sawHeader || data.Length % 3 != 0 || data.Length == 0 || data.Length > 768)
                    {
                        throw new InvalidDataException("Malformed PLTE chunk.");
                    }
                    palette = data.ToArray();
                    break;
                case "tRNS":
                    if (!sawHeader)
                    {
                        throw new InvalidDataException("tRNS before IHDR.");
                    }
                    if (data.Length > 256)
                    {
                        throw new InvalidDataException("Malformed tRNS chunk.");
                    }
                    trns = data.ToArray();
                    break;
                case "IDAT":
                    if (!sawHeader)
                    {
                        throw new InvalidDataException("IDAT before IHDR.");
                    }
                    if (firstIdat < 0)
                    {
                        firstIdat = pos - 12 - (int)length;
                    }
                    idatLength += data.Length;
                    break;
                case "IEND":
                    sawEnd = true;
                    break;
            }
            if (sawEnd)
            {
                break;
            }
        }

        if (!sawHeader || !sawEnd || idatLength == 0)
        {
            throw new InvalidDataException("PNG is missing required chunks.");
        }

        int channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new InvalidDataException($"Invalid PNG color type {colorType}."),
        };
        if (depth != 8 && depth != 16)
        {
            if (colorType == 3 || depth is 1 or 2 or 4)
            {
                throw new NotSupportedException($"PNG bit depth {depth} is not supported (only 8 and 16).");
            }
            throw new InvalidDataException($"Invalid PNG bit depth {depth} for color type {colorType}.");
        }
        if (colorType == 3 && depth != 8)
        {
            throw new NotSupportedException("Palette PNGs must use 8-bit indices.");
        }
        if (colorType == 3 && palette is null)
        {
            throw new InvalidDataException("Palette PNG has no PLTE chunk.");
        }

        int bytesPerSample = depth / 8;
        int bpp = channels * bytesPerSample;
        int stride = width * bpp;
        // A small file must not make the decoder allocate a huge image before the data turns out to be short.
        if ((long)height * (stride + 1) > idatLength * MaxInflateRatio || (long)width * height * 4 > Array.MaxLength)
        {
            throw new InvalidDataException("PNG image data is too short for the image size.");
        }

        byte[] compressed = JoinIdat(png, firstIdat, (int)idatLength);
        byte[] rgba = DecodeRows(compressed, width, height, stride, colorType, bytesPerSample, bpp, palette, trns);
        return new RgbaImage(width, height, 1, rgba);
    }

    /// <summary>Writes RGBA8 pixels, top row first, as a PNG (color type 6, filter 0).</summary>
    public static void Write(Stream output, int width, int height, ReadOnlySpan<byte> rgba)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (width <= 0 || height <= 0 || (Int128)width * height * 4 != rgba.Length)
        {
            throw new ArgumentException("Pixel data does not match the image size.", nameof(rgba));
        }

        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(output, "IHDR"u8, header);

        // The sequence of writes into the compressor is part of the output format: games pin hashes of these files.
        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            int rowBytes = width * 4;
            for (int y = 0; y < height; y++)
            {
                z.WriteByte(0);
                z.Write(rgba.Slice(y * rowBytes, rowBytes));
            }
        }
        WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(word, Crc32.Append(Crc32.Compute(type), data));
        output.Write(word);
    }

    /// <summary>Copies the data of the IDAT chunks, whose lengths are already validated, into one buffer.</summary>
    private static byte[] JoinIdat(ReadOnlySpan<byte> png, int pos, int total)
    {
        var joined = new byte[total];
        int copied = 0;
        while (copied < total)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(png[pos..]);
            if (png.Slice(pos + 4, 4).SequenceEqual("IDAT"u8))
            {
                png.Slice(pos + 8, length).CopyTo(joined.AsSpan(copied));
                copied += length;
            }
            pos += 12 + length;
        }
        return joined;
    }

    /// <summary>Inflates, unfilters and converts one scanline at a time.</summary>
    private static byte[] DecodeRows(byte[] compressed, int width, int height, int stride, int colorType,
        int bytesPerSample, int bpp, byte[]? palette, byte[]? trns)
    {
        using var z = new ZLibStream(new MemoryStream(compressed, writable: false), CompressionMode.Decompress);
        var rgba = new byte[width * height * 4];
        var line = new byte[stride + 1];
        var current = new byte[stride];
        var previous = new byte[stride]; // The row above the first one counts as zeros.
        for (int y = 0; y < height; y++)
        {
            if (z.ReadAtLeast(line, line.Length, throwOnEndOfStream: false) != line.Length)
            {
                throw new InvalidDataException("PNG image data has an unexpected size.");
            }
            Unfilter(line[0], line.AsSpan(1), current, previous, bpp);
            ConvertRow(current, rgba.AsSpan(y * width * 4, width * 4), colorType, bytesPerSample, palette, trns);
            (current, previous) = (previous, current);
        }
        if (z.ReadByte() != -1)
        {
            throw new InvalidDataException("PNG image data has an unexpected size.");
        }
        return rgba;
    }

    private static void Unfilter(byte filter, ReadOnlySpan<byte> line, Span<byte> dst, ReadOnlySpan<byte> prev, int bpp)
    {
        switch (filter)
        {
            case 0:
                line.CopyTo(dst);
                break;
            case 1:
                for (int i = 0; i < dst.Length; i++)
                {
                    int left = i >= bpp ? dst[i - bpp] : 0;
                    dst[i] = (byte)(line[i] + left);
                }
                break;
            case 2:
                for (int i = 0; i < dst.Length; i++)
                {
                    dst[i] = (byte)(line[i] + prev[i]);
                }
                break;
            case 3:
                for (int i = 0; i < dst.Length; i++)
                {
                    int left = i >= bpp ? dst[i - bpp] : 0;
                    dst[i] = (byte)(line[i] + ((left + prev[i]) >> 1));
                }
                break;
            case 4:
                for (int i = 0; i < dst.Length; i++)
                {
                    int left = i >= bpp ? dst[i - bpp] : 0;
                    int upLeft = i >= bpp ? prev[i - bpp] : 0;
                    dst[i] = (byte)(line[i] + Paeth(left, prev[i], upLeft));
                }
                break;
            default:
                throw new InvalidDataException($"Invalid PNG filter type {filter}.");
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }
        return pb <= pc ? b : c;
    }

    private static void ConvertRow(ReadOnlySpan<byte> row, Span<byte> rgba, int colorType, int bytesPerSample,
        byte[]? palette, byte[]? trns)
    {
        // tRNS color keys are stored as full 16-bit values for depth 16 and 8-bit values otherwise.
        int Sample(ReadOnlySpan<byte> row, int index)
        {
            return bytesPerSample == 2
                ? BinaryPrimitives.ReadUInt16BigEndian(row[(index * 2)..])
                : row[index];
        }
        int Byte(ReadOnlySpan<byte> row, int index)
        {
            return bytesPerSample == 2 ? row[index * 2] : row[index];
        }

        bool hasKey = trns is not null && colorType is 0 or 2;
        int keyGray = -1, keyR = -1, keyG = -1, keyB = -1;
        if (hasKey && trns is not null)
        {
            if (colorType == 0 && trns.Length >= 2)
            {
                keyGray = BinaryPrimitives.ReadUInt16BigEndian(trns);
            }
            else if (colorType == 2 && trns.Length >= 6)
            {
                keyR = BinaryPrimitives.ReadUInt16BigEndian(trns);
                keyG = BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(2));
                keyB = BinaryPrimitives.ReadUInt16BigEndian(trns.AsSpan(4));
            }
        }

        for (int x = 0, dst = 0; dst < rgba.Length; x++, dst += 4)
        {
            switch (colorType)
            {
                case 0:
                {
                    int g = Sample(row, x);
                    byte v = (byte)(bytesPerSample == 2 ? row[x * 2] : g);
                    rgba[dst] = rgba[dst + 1] = rgba[dst + 2] = v;
                    rgba[dst + 3] = (byte)(g == keyGray && keyGray >= 0 ? 0 : 255);
                    break;
                }
                case 2:
                {
                    int r = Sample(row, x * 3), gg = Sample(row, x * 3 + 1), b = Sample(row, x * 3 + 2);
                    rgba[dst] = (byte)Byte(row, x * 3);
                    rgba[dst + 1] = (byte)Byte(row, x * 3 + 1);
                    rgba[dst + 2] = (byte)Byte(row, x * 3 + 2);
                    bool keyed = keyR >= 0 && r == keyR && gg == keyG && b == keyB;
                    rgba[dst + 3] = (byte)(keyed ? 0 : 255);
                    break;
                }
                case 3:
                {
                    int idx = row[x];
                    int entries = palette!.Length / 3;
                    if (idx >= entries)
                    {
                        throw new InvalidDataException("PNG palette index out of range.");
                    }
                    rgba[dst] = palette[idx * 3];
                    rgba[dst + 1] = palette[idx * 3 + 1];
                    rgba[dst + 2] = palette[idx * 3 + 2];
                    rgba[dst + 3] = (byte)(trns is not null && idx < trns.Length ? trns[idx] : 255);
                    break;
                }
                case 4:
                {
                    byte v = (byte)Byte(row, x * 2);
                    rgba[dst] = rgba[dst + 1] = rgba[dst + 2] = v;
                    rgba[dst + 3] = (byte)Byte(row, x * 2 + 1);
                    break;
                }
                default:
                {
                    rgba[dst] = (byte)Byte(row, x * 4);
                    rgba[dst + 1] = (byte)Byte(row, x * 4 + 1);
                    rgba[dst + 2] = (byte)Byte(row, x * 4 + 2);
                    rgba[dst + 3] = (byte)Byte(row, x * 4 + 3);
                    break;
                }
            }
        }
    }
}
