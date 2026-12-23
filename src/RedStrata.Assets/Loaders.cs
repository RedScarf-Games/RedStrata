using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using System.Text.Json;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets;

// Built-in payload formats. All loaders validate every count and length before allocating, copy what they keep,
// and throw WireFormatException on malformed input.

internal static class LoaderSupport
{
    public static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static WireFormatException Fail(string message) => new(message);

    public static uint U32(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(offset, 4));

    public static ushort U16(ReadOnlySpan<byte> s, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(offset, 2));

    public static string DecodeUtf8(ReadOnlySpan<byte> s)
    {
        try
        {
            return StrictUtf8.GetString(s);
        }
        catch (DecoderFallbackException)
        {
            throw Fail("Invalid UTF-8 text.");
        }
    }
}

// ---------------------------------------------------------------------------------------------
// Texture (TEX ): 16-byte header, then pixel data laid out layer-major, mip-minor, RGBA8.
// ---------------------------------------------------------------------------------------------

/// <summary>Texture payload: RGBA8 pixels for every layer and mip level.</summary>
public sealed class TextureData
{
    private readonly int[] _mipOffsets;

    internal TextureData(int width, int height, int layers, bool srgb, byte[] pixels)
        : this(width, height, layers, TextureLoader.ComputeMipCount(width, height), srgb, pixels)
    {
    }

    private TextureData(int width, int height, int layers, int mipCount, bool srgb, byte[] pixels)
    {
        Width = width;
        Height = height;
        Layers = layers;
        IsSrgb = srgb;
        Pixels = pixels;
        MipCount = mipCount;
        _mipOffsets = new int[MipCount];
        int offset = 0;
        for (int m = 0; m < MipCount; m++)
        {
            _mipOffsets[m] = offset;
            offset += MipWidth(m) * MipHeight(m) * 4;
        }
        LayerStride = offset;
    }

    /// <summary>
    /// A texture built in code with one mip per layer: <paramref name="layers"/> holds whole RGBA8 layers, one after
    /// another, and their number follows from its length. The pixels are copied.
    /// </summary>
    public static TextureData FromLayers(int width, int height, ReadOnlySpan<byte> layers, bool srgb = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, TextureLoader.MaxDimension);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, TextureLoader.MaxDimension);
        long layerBytes = (long)width * height * 4;
        if (layers.IsEmpty || layers.Length > TextureLoader.MaxPixelBytes || layers.Length % layerBytes != 0
            || layers.Length / layerBytes > TextureLoader.MaxLayers)
        {
            throw new ArgumentException(
                $"{layers.Length} bytes are not 1..{TextureLoader.MaxLayers} layers of {width}x{height} RGBA8.", nameof(layers));
        }
        return new TextureData(width, height, (int)(layers.Length / layerBytes), 1, srgb, layers.ToArray());
    }

    public int Width { get; }
    public int Height { get; }
    public int Layers { get; }
    public int MipCount { get; }
    public bool IsSrgb { get; }
    /// <summary>Bytes per layer (all mips).</summary>
    public int LayerStride { get; }
    /// <summary>All pixel bytes.</summary>
    public byte[] Pixels { get; }

    public int MipWidth(int mip) => Math.Max(1, Width >> mip);
    public int MipHeight(int mip) => Math.Max(1, Height >> mip);
    public int MipSize(int mip) => MipWidth(mip) * MipHeight(mip) * 4;

    /// <summary>Byte offset of a layer/mip inside <see cref="Pixels"/>.</summary>
    public int MipOffset(int layer, int mip) => layer * LayerStride + _mipOffsets[mip];

    public ReadOnlySpan<byte> GetMip(int layer, int mip) => Pixels.AsSpan(MipOffset(layer, mip), MipSize(mip));
}

public sealed class TextureLoader : IAssetLoader<TextureData>
{
    /// <summary>Texture format id for RGBA8 (the only format in v1).</summary>
    public const byte FormatRgba8 = 1;
    private const int HeaderSize = 16;
    internal const int MaxDimension = 16384;
    internal const int MaxLayers = 2048;
    internal const long MaxPixelBytes = 1L << 30;

    public uint FourCC => AssetTypes.Texture;

    /// <summary>Number of mip levels in a full chain for the given base size.</summary>
    public static int ComputeMipCount(int width, int height) =>
        32 - BitOperations.LeadingZeroCount((uint)Math.Max(width, height));

    public TextureData Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        if (data.Length < HeaderSize) throw LoaderSupport.Fail("Texture header truncated.");
        uint width = LoaderSupport.U32(data, 0);
        uint height = LoaderSupport.U32(data, 4);
        int layers = LoaderSupport.U16(data, 8);
        byte format = data[10];
        byte mips = data[11];
        byte flags = data[12];

        if (width < 1 || width > MaxDimension || height < 1 || height > MaxDimension)
            throw LoaderSupport.Fail($"Texture size {width}x{height} out of range.");
        if (layers < 1 || layers > MaxLayers) throw LoaderSupport.Fail($"Texture layer count {layers} out of range.");
        if (format != FormatRgba8) throw LoaderSupport.Fail($"Unsupported texture format {format}.");

        int w = (int)width, h = (int)height;
        int expectedMips = ComputeMipCount(w, h);
        if (mips != expectedMips) throw LoaderSupport.Fail($"Texture has {mips} mips, expected {expectedMips}.");

        var probe = new TextureData(w, h, layers, (flags & 1) != 0, Array.Empty<byte>());
        long total = (long)probe.LayerStride * layers;
        if (total > MaxPixelBytes || total != data.Length - HeaderSize)
            throw LoaderSupport.Fail("Texture pixel data size mismatch.");

        return new TextureData(w, h, layers, (flags & 1) != 0, data.Slice(HeaderSize).ToArray());
    }
}

// ---------------------------------------------------------------------------------------------
// Voxel model (VXM ): 16-byte header, 256 RGBA palette entries, then 8-byte voxels.
// ---------------------------------------------------------------------------------------------

/// <summary>One occupied voxel.</summary>
public readonly record struct Voxel(ushort X, ushort Y, ushort Z, byte ColorIndex);

/// <summary>Voxel model payload.</summary>
public sealed class VoxelModelData
{
    internal VoxelModelData(int sizeX, int sizeY, int sizeZ, uint[] palette, Voxel[] voxels)
    {
        SizeX = sizeX;
        SizeY = sizeY;
        SizeZ = sizeZ;
        Palette = palette;
        Voxels = voxels;
    }

    public int SizeX { get; }
    public int SizeY { get; }
    public int SizeZ { get; }
    /// <summary>256 colors, little-endian RGBA packed as r | g&lt;&lt;8 | b&lt;&lt;16 | a&lt;&lt;24.</summary>
    public uint[] Palette { get; }
    public Voxel[] Voxels { get; }
}

public sealed class VoxelModelLoader : IAssetLoader<VoxelModelData>
{
    private const int HeaderSize = 16;
    private const int PaletteSize = 1024;
    private const int VoxelSize = 8;
    private const int MaxAxis = 256;
    private const uint MaxVoxels = 1u << 22;

    public uint FourCC => AssetTypes.VoxelModel;

    public VoxelModelData Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        if (data.Length < HeaderSize + PaletteSize) throw LoaderSupport.Fail("Voxel model truncated.");
        int sx = LoaderSupport.U16(data, 0);
        int sy = LoaderSupport.U16(data, 2);
        int sz = LoaderSupport.U16(data, 4);
        uint count = LoaderSupport.U32(data, 8);

        if (sx < 1 || sy < 1 || sz < 1 || sx > MaxAxis || sy > MaxAxis || sz > MaxAxis)
            throw LoaderSupport.Fail($"Voxel model size {sx}x{sy}x{sz} out of range.");
        if (count > MaxVoxels || count > (long)sx * sy * sz)
            throw LoaderSupport.Fail($"Voxel count {count} out of range.");
        if (data.Length != HeaderSize + PaletteSize + (long)count * VoxelSize)
            throw LoaderSupport.Fail("Voxel model size mismatch.");

        var palette = new uint[256];
        for (int i = 0; i < palette.Length; i++)
            palette[i] = LoaderSupport.U32(data, HeaderSize + i * 4);

        var voxels = new Voxel[count];
        int pos = HeaderSize + PaletteSize;
        for (int i = 0; i < voxels.Length; i++, pos += VoxelSize)
        {
            ushort x = LoaderSupport.U16(data, pos);
            ushort y = LoaderSupport.U16(data, pos + 2);
            ushort z = LoaderSupport.U16(data, pos + 4);
            if (x >= sx || y >= sy || z >= sz) throw LoaderSupport.Fail("Voxel outside model bounds.");
            voxels[i] = new Voxel(x, y, z, data[pos + 6]);
        }

        return new VoxelModelData(sx, sy, sz, palette, voxels);
    }
}

// ---------------------------------------------------------------------------------------------
// PCM audio (PCM ): 12-byte header, then interleaved int16 samples.
// ---------------------------------------------------------------------------------------------

/// <summary>Uncompressed 16-bit PCM audio.</summary>
public sealed class PcmAudioData
{
    internal PcmAudioData(int sampleRate, int channels, int frames, short[] samples)
    {
        SampleRate = sampleRate;
        Channels = channels;
        FrameCount = frames;
        Samples = samples;
    }

    /// <summary>
    /// Audio from interleaved 16-bit samples. The array is copied, so later changes to <paramref name="samples"/> do not
    /// affect the result. Channel count, sample rate and length have the same limits as <see cref="Sounds.Wav"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The samples are not whole frames, or there are too many of them.</exception>
    public static PcmAudioData FromSamples(short[] samples, int channels, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, Sounds.Wav.MaxChannels);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, Sounds.Wav.MinSampleRate);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, Sounds.Wav.MaxSampleRate);
        if (samples.Length % channels != 0)
            throw new ArgumentException($"{samples.Length} samples are not whole frames of {channels} channels.", nameof(samples));
        if (samples.Length > Sounds.Wav.MaxPcmBytes / 2)
            throw new ArgumentException("Too many samples.", nameof(samples));
        return new PcmAudioData(sampleRate, channels, samples.Length / channels, samples.AsSpan().ToArray());
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public int FrameCount { get; }
    /// <summary>Interleaved samples, length FrameCount * Channels.</summary>
    public short[] Samples { get; }
}

public sealed class PcmAudioLoader : IAssetLoader<PcmAudioData>
{
    private const int HeaderSize = 12;
    private const long MaxSamples = 1L << 28;

    public uint FourCC => AssetTypes.PcmAudio;

    public PcmAudioData Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        if (data.Length < HeaderSize) throw LoaderSupport.Fail("Audio header truncated.");
        uint rate = LoaderSupport.U32(data, 0);
        int channels = LoaderSupport.U16(data, 4);
        int bits = LoaderSupport.U16(data, 6);
        uint frames = LoaderSupport.U32(data, 8);

        if (rate < 1000 || rate > 384000) throw LoaderSupport.Fail($"Sample rate {rate} out of range.");
        if (channels < 1 || channels > 8) throw LoaderSupport.Fail($"Channel count {channels} out of range.");
        if (bits != 16) throw LoaderSupport.Fail($"Unsupported bit depth {bits}.");
        long sampleCount = (long)frames * channels;
        if (sampleCount > MaxSamples || data.Length != HeaderSize + sampleCount * 2)
            throw LoaderSupport.Fail("Audio sample data size mismatch.");

        var samples = new short[sampleCount];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data.Slice(HeaderSize + i * 2, 2));

        return new PcmAudioData((int)rate, channels, (int)frames, samples);
    }
}

// ---------------------------------------------------------------------------------------------
// String table (STR ): u32 count, then per entry u32 keyLen, key, u32 valueLen, value (UTF-8).
// ---------------------------------------------------------------------------------------------

/// <summary>Localization-style key/value table.</summary>
public sealed class StringTableData
{
    internal StringTableData(Dictionary<string, string> entries) => Entries = entries;

    /// <summary>Entries keyed by ordinal string key.</summary>
    public IReadOnlyDictionary<string, string> Entries { get; }

    /// <summary>Returns the value for <paramref name="key"/>, or <paramref name="fallback"/> when absent.</summary>
    public string Get(string key, string fallback) => Entries.TryGetValue(key, out string? v) ? v : fallback;
}

public sealed class StringTableLoader : IAssetLoader<StringTableData>
{
    private const uint MaxEntries = 1u << 20;
    private const uint MaxKeyBytes = 1u << 16;
    private const uint MaxValueBytes = 1u << 20;

    public uint FourCC => AssetTypes.StringTable;

    public StringTableData Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        if (data.Length < 4) throw LoaderSupport.Fail("String table truncated.");
        uint count = LoaderSupport.U32(data, 0);
        if (count > MaxEntries) throw LoaderSupport.Fail($"String table entry count {count} out of range.");

        int pos = 4;
        var entries = new Dictionary<string, string>(Math.Min((int)count, data.Length / 8), StringComparer.Ordinal);
        for (uint i = 0; i < count; i++)
        {
            string key = ReadString(data, ref pos, MaxKeyBytes);
            string value = ReadString(data, ref pos, MaxValueBytes);
            if (!entries.TryAdd(key, value)) throw LoaderSupport.Fail($"Duplicate string key '{key}'.");
        }
        if (pos != data.Length) throw LoaderSupport.Fail("Trailing bytes in string table.");

        return new StringTableData(entries);
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int pos, uint maxBytes)
    {
        if (pos > data.Length - 4) throw LoaderSupport.Fail("String table truncated.");
        uint len = LoaderSupport.U32(data, pos);
        pos += 4;
        if (len > maxBytes || len > data.Length - pos) throw LoaderSupport.Fail("String length out of range.");
        string s = LoaderSupport.DecodeUtf8(data.Slice(pos, (int)len));
        pos += (int)len;
        return s;
    }
}

// ---------------------------------------------------------------------------------------------
// Shader source (GLSL): strict UTF-8 text.
// ---------------------------------------------------------------------------------------------

/// <summary>GLSL source text after cooking (includes already resolved).</summary>
public sealed class ShaderSource
{
    internal ShaderSource(string text) => Text = text;

    public string Text { get; }
}

public sealed class ShaderSourceLoader : IAssetLoader<ShaderSource>
{
    private const int MaxBytes = 1 << 24;

    public uint FourCC => AssetTypes.Shader;

    public ShaderSource Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        if (data.Length > MaxBytes) throw LoaderSupport.Fail("Shader source too large.");
        return new ShaderSource(LoaderSupport.DecodeUtf8(data));
    }
}

// ---------------------------------------------------------------------------------------------
// JSON blob: validated UTF-8 JSON, parsed on demand by the caller.
// ---------------------------------------------------------------------------------------------

/// <summary>Validated UTF-8 JSON bytes.</summary>
public sealed class JsonBlob
{
    internal JsonBlob(byte[] utf8) => Utf8 = utf8;

    public byte[] Utf8 { get; }

    /// <summary>Parses the blob. The caller owns and must dispose the returned document.</summary>
    public JsonDocument ParseDocument() => JsonDocument.Parse(Utf8);
}

public sealed class JsonBlobLoader : IAssetLoader<JsonBlob>
{
    private const int MaxBytes = 1 << 26;

    public uint FourCC => AssetTypes.Json;

    public JsonBlob Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        if (data.Length > MaxBytes) throw LoaderSupport.Fail("JSON blob too large.");
        try
        {
            using JsonDocument doc = JsonDocument.Parse(data.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            throw LoaderSupport.Fail($"Invalid JSON in '{info.Path}'.");
        }
        return new JsonBlob(data.ToArray());
    }
}

// ---------------------------------------------------------------------------------------------
// Raw bytes.
// ---------------------------------------------------------------------------------------------

public sealed class RawLoader : IAssetLoader<byte[]>
{
    public uint FourCC => AssetTypes.Raw;

    public byte[] Parse(ReadOnlySpan<byte> data, AssetInfo info) => data.ToArray();
}

/// <summary>Registers every built-in loader.</summary>
public static class BuiltInLoaders
{
    public static void RegisterAll(AssetManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        manager.RegisterLoader(new TextureLoader());
        manager.RegisterLoader(new VoxelModelLoader());
        manager.RegisterLoader(new PcmAudioLoader());
        manager.RegisterLoader(new StringTableLoader());
        manager.RegisterLoader(new ShaderSourceLoader());
        manager.RegisterLoader(new JsonBlobLoader());
        manager.RegisterLoader(new RawLoader());
        manager.RegisterLoader(new MeshLoader());
    }
}
