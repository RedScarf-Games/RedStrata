using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using RedStrata.Assets.Images;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

public sealed class AssetsPngTests
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    private static void WriteChunk(MemoryStream ms, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        ms.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        ms.Write(typeBytes);
        ms.Write(data);
        var crcInput = new byte[4 + data.Length];
        Array.Copy(typeBytes, crcInput, 4);
        Array.Copy(data, 0, crcInput, 4, data.Length);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, PngCrc.Compute(crcInput));
        ms.Write(crc);
    }

    private static int Bpp(int colorType) => colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };

    private static int Channels(int colorType) => colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 };

    /// <summary>Encodes raw 8-bit scanlines (already in the colour type's layout) with the given per-row filter.</summary>
    internal static byte[] EncodePng(int width, int height, int colorType, byte[] raw, int[] filters, byte[]? palette = null, bool corruptIdatCrc = false, bool truncateIdat = false)
    {
        int bpp = Bpp(colorType);
        int stride = width * Channels(colorType);
        var filtered = new MemoryStream();
        var prev = new byte[stride];
        for (int y = 0; y < height; y++)
        {
            var line = raw.AsSpan(y * stride, stride);
            int f = filters[y % filters.Length];
            filtered.WriteByte((byte)f);
            for (int x = 0; x < stride; x++)
            {
                int a = x >= bpp ? line[x - bpp] : 0;
                int b = prev[x];
                int c = x >= bpp ? prev[x - bpp] : 0;
                int pred = f switch
                {
                    0 => 0,
                    1 => a,
                    2 => b,
                    3 => (a + b) / 2,
                    _ => Paeth(a, b, c),
                };
                filtered.WriteByte((byte)(line[x] - pred));
            }
            line.CopyTo(prev);
        }
        var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var buf = filtered.ToArray();
            z.Write(buf, 0, buf.Length);
        }
        var idat = compressed.ToArray();
        if (truncateIdat) Array.Resize(ref idat, idat.Length / 2);

        var ms = new MemoryStream();
        ms.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)height);
        ihdr[8] = 8; ihdr[9] = (byte)colorType; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(ms, "IHDR", ihdr);
        if (palette != null) WriteChunk(ms, "PLTE", palette);
        if (corruptIdatCrc)
        {
            var tmp = new MemoryStream();
            WriteChunk(tmp, "IDAT", idat);
            var bytes = tmp.ToArray();
            bytes[bytes.Length - 1] ^= 0xFF;
            ms.Write(bytes);
        }
        else
        {
            WriteChunk(ms, "IDAT", idat);
        }
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static byte[] Rgba(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)((i * 7 + i / 5) & 0xFF);
        return px;
    }

    [Test]
    public void AssetsPngRgbaAllFilters()
    {
        int w = 7, h = 5;
        var src = Rgba(w, h);
        var png = EncodePng(w, h, 6, src, new[] { 0, 1, 2, 3, 4 });
        var img = Png.Decode(png);
        Assert.Equal(w, img.Width);
        Assert.Equal(h, img.Height);
        Assert.SequenceEqual(src, img.Pixels);
    }

    [Test]
    public void AssetsPngRgbExpandsAlpha()
    {
        int w = 4, h = 2;
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)(i * 13);
        var img = Png.Decode(EncodePng(w, h, 2, rgb, new[] { 4, 3 }));
        for (int p = 0; p < w * h; p++)
        {
            Assert.Equal(rgb[p * 3], img.Pixels[p * 4]);
            Assert.Equal(rgb[p * 3 + 2], img.Pixels[p * 4 + 2]);
            Assert.Equal((byte)255, img.Pixels[p * 4 + 3]);
        }
    }

    [Test]
    public void AssetsPngGrayExpandsToRgb()
    {
        int w = 5, h = 3;
        var gray = new byte[w * h];
        for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(i * 17);
        var img = Png.Decode(EncodePng(w, h, 0, gray, new[] { 1, 2, 4 }));
        for (int p = 0; p < w * h; p++)
        {
            Assert.Equal(gray[p], img.Pixels[p * 4]);
            Assert.Equal(gray[p], img.Pixels[p * 4 + 1]);
            Assert.Equal(gray[p], img.Pixels[p * 4 + 2]);
            Assert.Equal((byte)255, img.Pixels[p * 4 + 3]);
        }
    }

    [Test]
    public void AssetsPngPaletteLooksUpColours()
    {
        int w = 3, h = 2;
        var palette = new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255 };
        var indices = new byte[] { 0, 1, 2, 2, 1, 0 };
        var img = Png.Decode(EncodePng(w, h, 3, indices, new[] { 0, 1 }, palette));
        for (int p = 0; p < w * h; p++)
        {
            int idx = indices[p];
            Assert.Equal(palette[idx * 3], img.Pixels[p * 4]);
            Assert.Equal(palette[idx * 3 + 1], img.Pixels[p * 4 + 1]);
            Assert.Equal(palette[idx * 3 + 2], img.Pixels[p * 4 + 2]);
        }
    }

    [Test]
    public void AssetsPngRejectsPaletteIndexOutOfRange()
    {
        var palette = new byte[] { 1, 2, 3 };
        var indices = new byte[] { 0, 5 };
        var png = EncodePng(2, 1, 3, indices, new[] { 0 }, palette);
        Assert.Throws<InvalidDataException>(() => Png.Decode(png));
    }

    [Test]
    public void AssetsPngRejectsBadSignature()
    {
        var png = EncodePng(2, 2, 6, Rgba(2, 2), new[] { 0 });
        png[1] = 0;
        Assert.Throws<InvalidDataException>(() => Png.Decode(png));
    }

    [Test]
    public void AssetsPngRejectsCorruptChunkCrc()
    {
        var png = EncodePng(2, 2, 6, Rgba(2, 2), new[] { 0 }, corruptIdatCrc: true);
        Assert.Throws<InvalidDataException>(() => Png.Decode(png));
    }

    [Test]
    public void AssetsPngRejectsTruncatedData()
    {
        var png = EncodePng(8, 8, 6, Rgba(8, 8), new[] { 0 });
        var cut = png.AsSpan(0, png.Length / 2).ToArray();
        Assert.Throws<InvalidDataException>(() => Png.Decode(cut));
    }

    [Test]
    public void AssetsPngRejectsTruncatedIdatStream()
    {
        var png = EncodePng(8, 8, 6, Rgba(8, 8), new[] { 0 }, truncateIdat: true);
        Assert.Throws<Exception>(() => Png.Decode(png));
    }

    [Test]
    public void AssetsPngRejectsHugeDimensions()
    {
        var png = EncodePng(1, 1, 6, Rgba(1, 1), new[] { 0 });
        // IHDR width at offset 16 (after 8-byte signature and 8-byte chunk header); patch and fix CRC.
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), 0x7FFFFFFF);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29, 4), PngCrc.Compute(png.AsSpan(12, 17)));
        Assert.Throws<InvalidDataException>(() => Png.Decode(png));
    }

    [Test]
    public void AssetsPngRejectsInterlaced()
    {
        var png = EncodePng(2, 2, 6, Rgba(2, 2), new[] { 0 });
        png[28] = 1; // interlace method byte
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29, 4), PngCrc.Compute(png.AsSpan(12, 17)));
        Assert.Throws<NotSupportedException>(() => Png.Decode(png));
    }
}

/// <summary>Independent CRC-32 (IEEE 802.3, reflected 0xEDB88320) as used by PNG chunks.</summary>
internal static class PngCrc
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
