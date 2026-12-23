using System;
using System.Buffers.Binary;
using System.IO;
using RedStrata.Assets.Images;
using RedStrata.Assets.Sounds;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>PNG, BMP and WAV codecs of the runtime module, and textures built in code.</summary>
public sealed class AssetsFormatTests
{
    private static byte[] Pixels(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i * 31 + i / 3);
        return rgba;
    }

    private static byte[] WritePng(int width, int height, byte[] rgba)
    {
        var stream = new MemoryStream();
        Png.Write(stream, width, height, rgba);
        return stream.ToArray();
    }

    private static byte[] WriteWav(short[] samples, int channels, int sampleRate)
    {
        var stream = new MemoryStream();
        Wav.Write(stream, samples, channels, sampleRate);
        return stream.ToArray();
    }

    [Test]
    public void PngRoundTripsOddSizesAndAlpha()
    {
        foreach ((int width, int height) in new[] { (1, 1), (1, 7), (7, 1), (3, 5), (17, 13) })
        {
            byte[] rgba = Pixels(width, height);
            byte[] file = WritePng(width, height, rgba);
            Assert.True(Png.TryReadSize(file, out int w, out int h));
            Assert.Equal(width, w);
            Assert.Equal(height, h);
            RgbaImage image = Png.Decode(file);
            Assert.Equal(width, image.Width);
            Assert.Equal(height, image.Height);
            Assert.Equal(1, image.Layers);
            Assert.SequenceEqual(rgba, image.Pixels);
        }
    }

    [Test]
    public void PngWriteRejectsMismatchedPixels()
    {
        Assert.Throws<ArgumentException>(() => Png.Write(new MemoryStream(), 2, 2, new byte[15]));
        Assert.Throws<ArgumentException>(() => Png.Write(new MemoryStream(), 0, 2, new byte[0]));
        // 4 * width * height wraps to zero in 32 and in 64 bits.
        Assert.Throws<ArgumentException>(() => Png.Write(new MemoryStream(), 1 << 30, 1 << 30, new byte[0]));
    }

    [Test]
    public void PngRejectsTruncationAtEveryLength()
    {
        byte[] file = WritePng(3, 2, Pixels(3, 2));
        for (int length = 0; length < file.Length; length++)
        {
            byte[] cut = file[..length];
            Assert.Throws<InvalidDataException>(() => Png.Decode(cut));
            _ = Png.TryReadSize(cut, out _, out _);
        }
    }

    [Test]
    public void PngRejectsHugeSizeWithoutData()
    {
        byte[] file = WritePng(1, 1, Pixels(1, 1));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(16), 16384);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(20), 16384);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(29), PngCrc.Compute(file.AsSpan(12, 17)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => Png.Decode(file));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20);
    }

    [Test]
    public void PngAcceptsTheLimitAndRejectsAboveIt()
    {
        byte[] file = WritePng(7, 5, Pixels(7, 5));
        Assert.Equal(7, Png.Decode(file, maxPixels: 35).Width);
        Assert.Throws<InvalidDataException>(() => Png.Decode(file, maxPixels: 34));
        Assert.Throws<ArgumentOutOfRangeException>(() => Png.Decode(file, maxPixels: 0));
        Assert.Equal(8192L * 8192, Png.DefaultMaxPixels);
    }

    [Test]
    public void PngDefaultLimitIsCheckedFromTheHeader()
    {
        // At the limit the header passes and the missing data is what gets reported.
        Assert.True(Refusal(8192, 8192).Contains("too short"));
        Assert.True(Refusal(8193, 8192).Contains("larger than the limit"));
        Assert.True(Refusal(16384, 16384).Contains("larger than the limit"));

        static string Refusal(uint width, uint height)
        {
            byte[] file = WritePng(1, 1, Pixels(1, 1));
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(16), width);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(20), height);
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(29), PngCrc.Compute(file.AsSpan(12, 17)));
            long before = GC.GetAllocatedBytesForCurrentThread();
            string message = "";
            try
            {
                Png.Decode(file);
            }
            catch (InvalidDataException e)
            {
                message = e.Message;
            }
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 16);
            return message;
        }
    }

    [Test]
    public void PngDecodeAllocatesLittleBeyondTheImage()
    {
        byte[] rgba = Pixels(1024, 1024);
        byte[] file = WritePng(1024, 1024, rgba);
        _ = Png.Decode(WritePng(1, 1, Pixels(1, 1)));

        long before = GC.GetAllocatedBytesForCurrentThread();
        RgbaImage image = Png.Decode(file);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.SequenceEqual(rgba, image.Pixels);
        Assert.True(allocated < rgba.Length + file.Length + (64 << 10), $"allocated {allocated} for {rgba.Length} and a file of {file.Length}");
    }

    [Test]
    public void PngJoinsImageDataSplitOverChunks()
    {
        byte[] rgba = Pixels(9, 7);
        byte[] file = WritePng(9, 7, rgba);
        // Signature and IHDR take 33 bytes; the one IDAT chunk ends where the 12 bytes of IEND begin.
        byte[] data = file[41..^16];
        var split = new MemoryStream();
        split.Write(file.AsSpan(0, 33));
        for (int i = 0; i < data.Length; i += 5)
        {
            Chunk(split, "IDAT"u8, data.AsSpan(i, Math.Min(5, data.Length - i)));
            Chunk(split, "teXt"u8, "between"u8);
        }
        split.Write(file.AsSpan(file.Length - 12));

        Assert.SequenceEqual(rgba, Png.Decode(split.ToArray()).Pixels);

        static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
        {
            byte[] chunk = new byte[12 + payload.Length];
            BinaryPrimitives.WriteInt32BigEndian(chunk, payload.Length);
            type.CopyTo(chunk.AsSpan(4));
            payload.CopyTo(chunk.AsSpan(8));
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + payload.Length), PngCrc.Compute(chunk.AsSpan(4, 4 + payload.Length)));
            output.Write(chunk);
        }
    }

    [Test]
    public void BmpPadsRowsAndStoresBottomRowFirst()
    {
        byte[] rgba =
        [
            1, 2, 3, 255, 4, 5, 6, 0, 7, 8, 9, 128,
            10, 11, 12, 255, 13, 14, 15, 255, 16, 17, 18, 255,
        ];
        var stream = new MemoryStream();
        Bmp.Write(stream, 3, 2, rgba);

        byte[] expected =
        [
            (byte)'B', (byte)'M', 78, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0,
            40, 0, 0, 0, 3, 0, 0, 0, 2, 0, 0, 0, 1, 0, 24, 0, 0, 0, 0, 0,
            24, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            12, 11, 10, 15, 14, 13, 18, 17, 16, 0, 0, 0,
            3, 2, 1, 6, 5, 4, 9, 8, 7, 0, 0, 0,
        ];
        Assert.SequenceEqual(expected, stream.ToArray());
    }

    [Test]
    public void BmpRejectsMismatchedPixels()
    {
        Assert.Throws<ArgumentException>(() => Bmp.Write(new MemoryStream(), 2, 2, new byte[12]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Bmp.Write(new MemoryStream(), 0, 2, new byte[0]));
        Assert.Throws<ArgumentException>(() => Bmp.Write(new MemoryStream(), 1 << 30, 1 << 30, new byte[0]));
    }

    [Test]
    public void WavMonoHasCanonicalHeader()
    {
        byte[] expected =
        [
            (byte)'R', (byte)'I', (byte)'F', (byte)'F', 40, 0, 0, 0, (byte)'W', (byte)'A', (byte)'V', (byte)'E',
            (byte)'f', (byte)'m', (byte)'t', (byte)' ', 16, 0, 0, 0, 1, 0, 1, 0,
            0x40, 0x1F, 0, 0, 0x80, 0x3E, 0, 0, 2, 0, 16, 0,
            (byte)'d', (byte)'a', (byte)'t', (byte)'a', 4, 0, 0, 0, 0x34, 0x12, 0xFF, 0xFF,
        ];
        Assert.SequenceEqual(expected, WriteWav([0x1234, -1], 1, 8000));
    }

    [Test]
    public void WavRoundTripsMonoAndStereo()
    {
        short[] samples = [0, 1, -1, short.MaxValue, short.MinValue, 1234];
        foreach (int channels in new[] { 1, 2 })
        {
            PcmAudioData audio = Wav.Decode(WriteWav(samples, channels, 22050));
            Assert.Equal(channels, audio.Channels);
            Assert.Equal(22050, audio.SampleRate);
            Assert.Equal(samples.Length / channels, audio.FrameCount);
            Assert.SequenceEqual(samples, audio.Samples);
        }
        Assert.Equal(0, Wav.Decode(WriteWav([], 1, 8000)).FrameCount);
    }

    [Test]
    public void WavWriteRejectsInvalidArguments()
    {
        Assert.Throws<ArgumentException>(() => WriteWav([1, 2, 3], 2, 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteWav([], 0, 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteWav([], 9, 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => WriteWav([], 1, 0));
    }

    [Test]
    public void WavRejectsTruncationAtEveryLength()
    {
        byte[] file = WriteWav([1, 2, 3, 4], 2, 8000);
        for (int length = 0; length < file.Length; length++)
        {
            byte[] cut = file[..length];
            Assert.Throws<WireFormatException>(() => Wav.Decode(cut));
        }
    }

    [Test]
    public void WavRejectsHostileFields()
    {
        static void Rejects(int offset, uint value, int bytes)
        {
            byte[] file = WriteWav([1, 2], 1, 8000);
            for (int i = 0; i < bytes; i++) file[offset + i] = (byte)(value >> (8 * i));
            Assert.Throws<WireFormatException>(() => Wav.Decode(file));
        }

        Rejects(16, uint.MaxValue, 4); // fmt size
        Rejects(16, 8, 4);
        Rejects(20, 2, 2); // format tag
        Rejects(20, 0xFFFE, 2); // extensible without the extension
        Rejects(22, 0, 2); // channels
        Rejects(22, 65535, 2);
        Rejects(24, uint.MaxValue, 4); // sample rate
        Rejects(32, 0, 2); // block align
        Rejects(34, 12, 2); // bits
        Rejects(40, uint.MaxValue, 4); // data size
        Rejects(40, 3, 4); // half a frame
    }

    [Test]
    public void TextureFromLayersHasOneMipPerLayer()
    {
        byte[] layers = Pixels(3, 4); // Two layers of 3x2.
        TextureData texture = TextureData.FromLayers(3, 2, layers, srgb: true);
        Assert.Equal(2, texture.Layers);
        Assert.Equal(1, texture.MipCount);
        Assert.Equal(24, texture.LayerStride);
        Assert.True(texture.IsSrgb);
        Assert.SequenceEqual(layers, texture.Pixels);
        Assert.SequenceEqual(layers[24..], texture.GetMip(1, 0).ToArray());
        layers[0]++;
        Assert.True(texture.Pixels[0] != layers[0]);
    }

    [Test]
    public void TextureFromLayersRejectsBadSizes()
    {
        Assert.Throws<ArgumentException>(() => TextureData.FromLayers(2, 2, new byte[0]));
        Assert.Throws<ArgumentException>(() => TextureData.FromLayers(2, 2, new byte[17]));
        Assert.Throws<ArgumentException>(() => TextureData.FromLayers(1, 1, new byte[4 * 2049]));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextureData.FromLayers(0, 2, new byte[16]));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextureData.FromLayers(16385, 1, new byte[16385 * 4]));
    }
}
