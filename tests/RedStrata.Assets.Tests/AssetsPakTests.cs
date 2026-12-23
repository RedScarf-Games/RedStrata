using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RedStrata.Assets;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

public sealed class AssetsPakTests
{
    private static byte[] Payload(int length, int seed)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)((i * 31 + seed) & 0xFF);
        return data;
    }

    private static byte[] BuildSample(PakCompression compression, out List<PakInput> inputs)
    {
        var a = Encoding.UTF8.GetBytes(new string('a', 4000));
        inputs = new List<PakInput>
        {
            new("textures/a.png", AssetTypes.Texture, compression, a),
            new("data/b.json", AssetTypes.Json, compression, Payload(1000, 7)),
            new("raw/c.bin", AssetTypes.Raw, compression, Payload(33, 3), new[] { AssetId.FromPath("textures/a.png") }),
        };
        return RsPakWriter.Build(inputs);
    }

    [Test]
    public void AssetsPakRoundTripNone()
    {
        var bytes = BuildSample(PakCompression.None, out var inputs);
        using var pak = RsPakFile.FromBytes(bytes, "test");
        Assert.Equal(inputs.Count, pak.Count);
        foreach (var input in inputs)
        {
            Assert.True(pak.TryFind(AssetId.FromPath(input.Path), out int index));
            var info = pak.GetInfo(index);
            Assert.Equal(input.FourCC, info.FourCC);
            Assert.SequenceEqual(input.Data, pak.ReadDecompressed(index));
        }
    }

    [Test]
    public void AssetsPakRoundTripDeflateAndBrotli()
    {
        foreach (var compression in new[] { PakCompression.Deflate, PakCompression.Brotli })
        {
            var bytes = BuildSample(compression, out var inputs);
            using var pak = RsPakFile.FromBytes(bytes, "test");
            foreach (var input in inputs)
            {
                Assert.True(pak.TryFind(AssetId.FromPath(input.Path), out int index));
                Assert.SequenceEqual(input.Data, pak.ReadDecompressed(index));
            }
        }
    }

    [Test]
    public void AssetsPakCompressionFallsBackToNoneWhenNotSmaller()
    {
        var bytes = BuildSample(PakCompression.Deflate, out _);
        using var pak = RsPakFile.FromBytes(bytes, "test");
        Assert.True(pak.TryFind(AssetId.FromPath("raw/c.bin"), out int index));
        Assert.Equal(PakCompression.None, pak.GetInfo(index).Compression);
        Assert.True(pak.TryFind(AssetId.FromPath("textures/a.png"), out int big));
        Assert.Equal(PakCompression.Deflate, pak.GetInfo(big).Compression);
    }

    [Test]
    public void AssetsPakUncompressedBlobsAreAligned()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        using var pak = RsPakFile.FromBytes(bytes, "test");
        for (int i = 0; i < pak.Count; i++)
        {
            Assert.Equal(0L, pak.GetInfo(i).DataOffset % RsPakFormat.MappedAlignment);
        }
    }

    [Test]
    public void AssetsPakDependenciesRoundTrip()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        using var pak = RsPakFile.FromBytes(bytes, "test");
        Assert.True(pak.TryFind(AssetId.FromPath("raw/c.bin"), out int index));
        var deps = pak.Dependencies(index);
        Assert.Equal(1, deps.Length);
        Assert.Equal(AssetId.FromPath("textures/a.png"), deps[0]);
    }

    [Test]
    public void AssetsPakMissingIdNotFound()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        using var pak = RsPakFile.FromBytes(bytes, "test");
        Assert.False(pak.TryFind(AssetId.FromPath("nope/missing.bin"), out _));
    }

    [Test]
    public void AssetsPakRejectsBadMagic()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        bytes[0] ^= 0xFF;
        Assert.Throws<WireFormatException>(() => RsPakFile.FromBytes(bytes, "test").Dispose());
    }

    [Test]
    public void AssetsPakRejectsHeaderChecksumMismatch()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        bytes[9] ^= 0x01; // entryCount region, covered by header CRC
        Assert.Throws<WireFormatException>(() => RsPakFile.FromBytes(bytes, "test").Dispose());
    }

    [Test]
    public void AssetsPakRejectsTocChecksumMismatch()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        int tocStart = 64 + 8; // first entry id bytes; TOC CRC covers [64, nameEnd)
        bytes[tocStart] ^= 0x01;
        Assert.Throws<WireFormatException>(() => RsPakFile.FromBytes(bytes, "test").Dispose());
    }

    [Test]
    public void AssetsPakRejectsTruncatedInput()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        var truncated = new byte[bytes.Length / 2];
        Array.Copy(bytes, truncated, truncated.Length);
        Assert.Throws<WireFormatException>(() => RsPakFile.FromBytes(truncated, "test").Dispose());
    }

    [Test]
    public void AssetsPakRejectsTinyInput()
    {
        Assert.Throws<WireFormatException>(() => RsPakFile.FromBytes(new byte[10], "test").Dispose());
    }

    [Test]
    public void AssetsPakRejectsHugeEntryCount()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        // Set entryCount to a value above MaxEntries, then fix up the header CRC so only the limit trips.
        BitConverter.TryWriteBytes(bytes.AsSpan(8, 4), RsPakFormat.MaxEntries + 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52, 4), Crc32C.Compute(bytes.AsSpan(0, 52)));
        Assert.Throws<WireFormatException>(() => RsPakFile.FromBytes(bytes, "test").Dispose());
    }

    [Test]
    public void AssetsPakRejectsDuplicateIds()
    {
        var a = new PakInput("x/dup.bin", AssetTypes.Raw, PakCompression.None, Payload(8, 1));
        var b = new PakInput("x/dup.bin", AssetTypes.Raw, PakCompression.None, Payload(8, 2));
        Assert.Throws<ArgumentException>(() => RsPakWriter.Build(new[] { a, b }));
    }

    [Test]
    public void AssetsPakCorruptPayloadFailsIntegrity()
    {
        var bytes = BuildSample(PakCompression.None, out _);
        using var probe = RsPakFile.FromBytes(bytes, "test");
        Assert.True(probe.TryFind(AssetId.FromPath("data/b.json"), out int index));
        int offset = (int)probe.GetInfo(index).DataOffset;
        bytes[offset + 5] ^= 0xFF;
        using var pak = RsPakFile.FromBytes(bytes, "test");
        Assert.True(pak.TryFind(AssetId.FromPath("data/b.json"), out int idx));
        Assert.Throws<WireFormatException>(() => pak.ReadDecompressed(idx));
    }
}
