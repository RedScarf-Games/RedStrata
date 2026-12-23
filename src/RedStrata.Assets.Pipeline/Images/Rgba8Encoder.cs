using System;
using System.Buffers.Binary;
using System.Numerics;
using RedStrata.Assets.Images;

namespace RedStrata.Assets.Pipeline.Images;

/// <summary>
/// Uncompressed RGBA8 TEX encoder. Output layout (matches TextureLoader):
/// 16-byte header (width u32, height u32, layers u16, format u8, mips u8, flags u8, 3 reserved bytes),
/// then per layer, mip 0..N-1, row-major RGBA8. Mips use a 2x2 box filter with clamped edges;
/// when sRGB is set, averaging happens in linear light.
/// </summary>
public sealed class Rgba8Encoder : ITextureEncoder
{
    public const int HeaderSize = 16;
    public const byte Format = 1;

    private static readonly float[] SrgbToLinear = BuildSrgbToLinear();

    public byte FormatId => Format;

    public static int ComputeMipCount(int width, int height)
    {
        int max = Math.Max(width, height);
        return 32 - BitOperations.LeadingZeroCount((uint)max);
    }

    public byte[] Encode(RgbaImage image, bool srgb)
    {
        int mips = ComputeMipCount(image.Width, image.Height);
        long layerStride = 0;
        for (int m = 0; m < mips; m++)
        {
            layerStride += MipSize(image.Width, image.Height, m);
        }
        long total = HeaderSize + layerStride * image.Layers;
        if (total > int.MaxValue)
        {
            throw new InvalidOperationException("Texture too large to encode.");
        }

        var output = new byte[total];
        var span = output.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)image.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)image.Height);
        BinaryPrimitives.WriteUInt16LittleEndian(span[8..], (ushort)image.Layers);
        span[10] = Format;
        span[11] = (byte)mips;
        span[12] = (byte)(srgb ? 1 : 0);

        int dst = HeaderSize;
        for (int layer = 0; layer < image.Layers; layer++)
        {
            int w = image.Width, h = image.Height;
            ReadOnlySpan<byte> src = image.Pixels.AsSpan(layer * image.LayerBytes, image.LayerBytes);
            for (int m = 0; m < mips; m++)
            {
                if (m == 0)
                {
                    src.CopyTo(output.AsSpan(dst, src.Length));
                }
                else
                {
                    int nw = Math.Max(1, w >> 1), nh = Math.Max(1, h >> 1);
                    Downsample(src, w, h, output.AsSpan(dst, nw * nh * 4), nw, nh, srgb);
                    src = output.AsSpan(dst, nw * nh * 4);
                    w = nw;
                    h = nh;
                }
                dst += MipSize(image.Width, image.Height, m);
            }
        }
        return output;
    }

    public static int MipSize(int width, int height, int mip)
    {
        int w = Math.Max(1, width >> mip), h = Math.Max(1, height >> mip);
        return w * h * 4;
    }

    private static void Downsample(ReadOnlySpan<byte> src, int w, int h, Span<byte> dst, int nw, int nh, bool srgb)
    {
        for (int y = 0; y < nh; y++)
        {
            int y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
            for (int x = 0; x < nw; x++)
            {
                int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1);
                int i00 = (y0 * w + x0) * 4, i01 = (y0 * w + x1) * 4;
                int i10 = (y1 * w + x0) * 4, i11 = (y1 * w + x1) * 4;
                int o = (y * nw + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    dst[o + c] = Average4(src[i00 + c], src[i01 + c], src[i10 + c], src[i11 + c], srgb);
                }
                // Alpha is always stored linearly.
                int a = src[i00 + 3] + src[i01 + 3] + src[i10 + 3] + src[i11 + 3];
                dst[o + 3] = (byte)((a + 2) >> 2);
            }
        }
    }

    private static byte Average4(byte a, byte b, byte c, byte d, bool srgb)
    {
        if (!srgb)
        {
            return (byte)((a + b + c + d + 2) >> 2);
        }
        float lin = (SrgbToLinear[a] + SrgbToLinear[b] + SrgbToLinear[c] + SrgbToLinear[d]) * 0.25f;
        return LinearToSrgb8(lin);
    }

    private static float[] BuildSrgbToLinear()
    {
        var table = new float[256];
        for (int i = 0; i < 256; i++)
        {
            double v = i / 255.0;
            table[i] = (float)(v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));
        }
        return table;
    }

    private static byte LinearToSrgb8(float lin)
    {
        double v = Math.Clamp(lin, 0f, 1f);
        double s = v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1.0 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Round(s * 255.0), 0, 255);
    }
}
