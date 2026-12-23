using System;

namespace RedStrata.Assets.Images;

/// <summary>An 8-bit RGBA image stack. Pixels are layer-major, then row-major, 4 bytes per pixel.</summary>
public sealed class RgbaImage
{
    public RgbaImage(int width, int height, int layers, byte[] pixels)
    {
        if (width <= 0 || height <= 0 || layers <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }
        long expected = (long)width * height * 4 * layers;
        if (pixels is null || pixels.LongLength != expected)
        {
            throw new ArgumentException($"Pixel buffer must be {expected} bytes.", nameof(pixels));
        }
        Width = width;
        Height = height;
        Layers = layers;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public int Layers { get; }
    public byte[] Pixels { get; }

    public int LayerBytes => Width * Height * 4;
}
