using System;
using System.IO;
using RedStrata.Assets.Images;
using RedStrata.Core.IO;
using RedStrata.Platform;

namespace RedStrata.App;

/// <summary>Reads the drawn frame and writes it as a picture.</summary>
public static unsafe class Screenshot
{
    /// <summary>The window's back buffer as opaque RGBA, top row first. Call it after drawing and before the swap.</summary>
    public static byte[] ReadRgba(IGameWindow window)
    {
        const uint readFramebuffer = 0x8CA8, readFramebufferBinding = 0x8CAA, rgba = 0x1908, unsignedByte = 0x1401;
        ArgumentNullException.ThrowIfNull(window);
        int width = window.Width, height = window.Height;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("A minimised window has no picture.");
        }

        var getInteger = (delegate* unmanaged<uint, int*, void>)Resolve(window, "glGetIntegerv");
        var bindFramebuffer = (delegate* unmanaged<uint, uint, void>)Resolve(window, "glBindFramebuffer");
        var readPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)Resolve(window, "glReadPixels");
        byte[] pixels = new byte[checked(width * height * 4)];

        // The game may still have a render target bound.
        int bound = 0;
        getInteger(readFramebufferBinding, &bound);
        bindFramebuffer(readFramebuffer, 0);
        fixed (byte* p = pixels)
        {
            readPixels(0, 0, width, height, rgba, unsignedByte, p);
        }

        bindFramebuffer(readFramebuffer, (uint)bound);
        FlipRows(pixels, width * 4);
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255; // Blending leaves any alpha there, but a window is not transparent.
        }

        return pixels;
    }

    /// <summary>
    /// Writes RGBA pixels, top row first, as a PNG or BMP file. The extension of the path decides; another one throws
    /// <see cref="ArgumentException"/>. BMP has no alpha. Creates the directory if it is missing.
    /// </summary>
    public static void Write(string path, int width, int height, ReadOnlySpan<byte> rgba)
    {
        CheckPath(path, nameof(path));
        using var file = new MemoryStream();
        if (HasExtension(path, ".png"))
        {
            Png.Write(file, width, height, rgba);
        }
        else
        {
            Bmp.Write(file, width, height, rgba);
        }

        new PhysicalFileSystem().WriteAllBytesAtomic(path, file.GetBuffer().AsSpan(0, (int)file.Length));
    }

    internal static bool IsSupported(string path) => HasExtension(path, ".png") || HasExtension(path, ".bmp");

    /// <summary>Returns the path if a picture can be written there.</summary>
    internal static string CheckPath(string? path, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, name);
        return IsSupported(path) ? path : throw new ArgumentException($"A screenshot is a .png or .bmp file, not '{path}'.", name);
    }

    private static bool HasExtension(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static void FlipRows(byte[] pixels, int stride)
    {
        byte[] row = new byte[stride];
        for (int top = 0, bottom = pixels.Length - stride; top < bottom; top += stride, bottom -= stride)
        {
            pixels.AsSpan(top, stride).CopyTo(row);
            pixels.AsSpan(bottom, stride).CopyTo(pixels.AsSpan(top));
            row.CopyTo(pixels.AsSpan(bottom));
        }
    }

    private static void* Resolve(IGameWindow window, string name)
    {
        IntPtr address = window.GetProcAddress(name);
        return address != IntPtr.Zero ? (void*)address : throw new InvalidOperationException($"{name} is missing.");
    }
}
