using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>Happy-path and malformed-input coverage for the built-in asset loaders.</summary>
public sealed partial class AssetsRuntimeLoaderTests
{
    private static AssetInfo Info(uint fourCC, byte[] data)
    {
        var source = new MemSource("loader-test", 0);
        return source.Add("loader/test.bin", fourCC, data);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int total = 0;
        foreach (byte[] p in parts) total += p.Length;
        byte[] result = new byte[total];
        int pos = 0;
        foreach (byte[] p in parts)
        {
            p.CopyTo(result, pos);
            pos += p.Length;
        }
        return result;
    }

    private static byte[] U8(params byte[] values) => values;

    private static byte[] U16(ushort v)
    {
        byte[] b = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        return b;
    }

    private static byte[] U32(uint v)
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        return b;
    }

    private static byte[] Zeros(int count) => new byte[count];

    // ----- Texture (TEX ): 16-byte header: u32 w, u32 h, u16 layers, u8 format, u8 mips, u8 flags.

    private static byte[] TextureHeader(uint w, uint h, ushort layers, byte format, byte mips, byte flags) =>
        Concat(U32(w), U32(h), U16(layers), U8(format, mips, flags), Zeros(3));

    [Test]
    public void AssetsRuntimeTextureParsesValidMipChain()
    {
        // 2x2 RGBA8, one layer, two mips: 16 bytes mip0 + 4 bytes mip1.
        byte[] pixels = new byte[20];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i + 1);
        byte[] data = Concat(TextureHeader(2, 2, 1, TextureLoader.FormatRgba8, 2, 1), pixels);

        TextureData tex = new TextureLoader().Parse(data, Info(AssetTypes.Texture, data));

        Assert.Equal(2, tex.Width);
        Assert.Equal(2, tex.Height);
        Assert.Equal(1, tex.Layers);
        Assert.Equal(2, tex.MipCount);
        Assert.True(tex.IsSrgb);
        Assert.SequenceEqual(pixels, tex.Pixels);
        Assert.Equal(4, tex.MipSize(1));
    }

    [Test]
    public void AssetsRuntimeTextureSrgbFlagIsReadFromBitZero()
    {
        byte[] data = Concat(TextureHeader(1, 1, 1, TextureLoader.FormatRgba8, 1, 0), Zeros(4));
        TextureData tex = new TextureLoader().Parse(data, Info(AssetTypes.Texture, data));
        Assert.False(tex.IsSrgb);
    }

    [Test]
    public void AssetsRuntimeTextureRejectsMalformedInput()
    {
        var loader = new TextureLoader();
        byte[] truncated = Zeros(8);
        byte[] badFormat = Concat(TextureHeader(1, 1, 1, 2, 1, 0), Zeros(4));
        byte[] badMips = Concat(TextureHeader(2, 2, 1, TextureLoader.FormatRgba8, 1, 0), Zeros(16));
        byte[] zeroWidth = Concat(TextureHeader(0, 1, 1, TextureLoader.FormatRgba8, 1, 0), Zeros(4));
        byte[] zeroLayers = Concat(TextureHeader(1, 1, 0, TextureLoader.FormatRgba8, 1, 0), Zeros(4));
        byte[] shortPixels = Concat(TextureHeader(1, 1, 1, TextureLoader.FormatRgba8, 1, 0), Zeros(3));
        byte[] longPixels = Concat(TextureHeader(1, 1, 1, TextureLoader.FormatRgba8, 1, 0), Zeros(5));

        foreach (byte[] bad in new[] { truncated, badFormat, badMips, zeroWidth, zeroLayers, shortPixels, longPixels })
        {
            byte[] captured = bad;
            Assert.Throws<WireFormatException>(() => loader.Parse(captured, Info(AssetTypes.Texture, captured)));
        }
    }

    // ----- Voxel model (VXM ): u16 sx, sy, sz, u32 count, 4 reserved; 256 u32 palette; 8-byte voxels.

    private static byte[] VoxelHeader(ushort sx, ushort sy, ushort sz, uint count) =>
        Concat(U16(sx), U16(sy), U16(sz), Zeros(2), U32(count), Zeros(4));

    private static byte[] Voxel(ushort x, ushort y, ushort z, byte color) =>
        Concat(U16(x), U16(y), U16(z), U8(color), Zeros(1));

    [Test]
    public void AssetsRuntimeVoxelModelParsesValidModel()
    {
        byte[] palette = new byte[1024];
        BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan(7 * 4), 0xFF00FF00u);
        byte[] data = Concat(VoxelHeader(2, 2, 2, 1), palette, Voxel(1, 0, 1, 7));

        VoxelModelData model = new VoxelModelLoader().Parse(data, Info(AssetTypes.VoxelModel, data));

        Assert.Equal(2, model.SizeX);
        Assert.Equal(2, model.SizeY);
        Assert.Equal(2, model.SizeZ);
        Assert.Equal(256, model.Palette.Length);
        Assert.Equal(0xFF00FF00u, model.Palette[7]);
        Assert.Equal(1, model.Voxels.Length);
        Assert.Equal((ushort)1, model.Voxels[0].X);
        Assert.Equal((ushort)1, model.Voxels[0].Z);
        Assert.Equal((byte)7, model.Voxels[0].ColorIndex);
    }

    [Test]
    public void AssetsRuntimeVoxelModelRejectsMalformedInput()
    {
        var loader = new VoxelModelLoader();
        byte[] palette = new byte[1024];
        byte[] truncated = Zeros(100);
        byte[] outOfBounds = Concat(VoxelHeader(2, 2, 2, 1), palette, Voxel(2, 0, 0, 1));
        byte[] countTooLarge = Concat(VoxelHeader(2, 2, 2, 9), palette, Zeros(72));
        byte[] lengthMismatch = Concat(VoxelHeader(2, 2, 2, 1), palette, Voxel(0, 0, 0, 1), U8(0));
        byte[] zeroAxis = Concat(VoxelHeader(0, 2, 2, 0), palette);
        byte[] oversizedAxis = Concat(VoxelHeader(257, 1, 1, 0), palette);

        foreach (byte[] bad in new[] { truncated, outOfBounds, countTooLarge, lengthMismatch, zeroAxis, oversizedAxis })
        {
            byte[] captured = bad;
            Assert.Throws<WireFormatException>(() => loader.Parse(captured, Info(AssetTypes.VoxelModel, captured)));
        }
    }

    // ----- PCM audio (PCM ): u32 rate, u16 channels, u16 bits, u32 frames; then int16 samples.

    private static byte[] PcmHeader(uint rate, ushort channels, ushort bits, uint frames) =>
        Concat(U32(rate), U16(channels), U16(bits), U32(frames));

    [Test]
    public void AssetsRuntimePcmAudioParsesValidStereo()
    {
        byte[] samples = Concat(U16(1), U16(0xFFFF), U16(2), U16(3), U16(0x8000), U16(4));
        byte[] data = Concat(PcmHeader(48000, 2, 16, 3), samples);

        PcmAudioData audio = new PcmAudioLoader().Parse(data, Info(AssetTypes.PcmAudio, data));

        Assert.Equal(48000, audio.SampleRate);
        Assert.Equal(2, audio.Channels);
        Assert.Equal(3, audio.FrameCount);
        Assert.Equal(6, audio.Samples.Length);
        Assert.Equal((short)1, audio.Samples[0]);
        Assert.Equal((short)-1, audio.Samples[1]);
        Assert.Equal(short.MinValue, audio.Samples[4]);
    }

    [Test]
    public void AssetsRuntimePcmAudioRejectsMalformedInput()
    {
        var loader = new PcmAudioLoader();
        byte[] truncated = Zeros(6);
        byte[] lowRate = Concat(PcmHeader(500, 1, 16, 0));
        byte[] noChannels = Concat(PcmHeader(44100, 0, 16, 0));
        byte[] eightBit = Concat(PcmHeader(44100, 1, 8, 1), Zeros(1));
        byte[] shortSamples = Concat(PcmHeader(44100, 1, 16, 4), Zeros(6));
        byte[] extraSamples = Concat(PcmHeader(44100, 1, 16, 1), Zeros(4));

        foreach (byte[] bad in new[] { truncated, lowRate, noChannels, eightBit, shortSamples, extraSamples })
        {
            byte[] captured = bad;
            Assert.Throws<WireFormatException>(() => loader.Parse(captured, Info(AssetTypes.PcmAudio, captured)));
        }
    }
}
