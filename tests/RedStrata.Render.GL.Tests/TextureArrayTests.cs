using System;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

public sealed unsafe class TextureArrayTests
{
    [Test(Category = "gl")]
    public void CreateUploadsTheGivenMipsOfEveryLayer()
    {
        using IGameWindow window = Open();
        var gl = new GlApi(window.GetProcAddress);

        // Two layers of 4 x 2, 2 x 1 and 1 x 1. Every byte is different.
        byte[] pixels = new byte[2 * (8 + 2 + 1) * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i + 1);
        }

        using GlTextureArray array = GlTextureArray.Create(gl, 4, 2, 2, 3, pixels);
        Assert.Equal("4 2 2 3", $"{array.Width} {array.Height} {array.Layers} {array.MipCount}");
        Assert.SequenceEqual([.. pixels[..32], .. pixels[44..76]], Read(window, gl, array, 0, 4 * 2));
        Assert.SequenceEqual([.. pixels[32..40], .. pixels[76..84]], Read(window, gl, array, 1, 2 * 1));
        Assert.SequenceEqual([.. pixels[40..44], .. pixels[84..88]], Read(window, gl, array, 2, 1));

        // Fewer mips than the full chain stay as they are.
        using GlTextureArray two = GlTextureArray.Create(gl, 4, 2, 1, 2, pixels.AsSpan(0, 40));
        Assert.Equal(2, two.MipCount);
        Assert.SequenceEqual(pixels[32..40], Read(window, gl, two, 1, 2));
        Assert.Equal(0u, gl.GetError());
    }

    [Test(Category = "gl")]
    public void CreateGeneratesTheMipsThatAreMissing()
    {
        using IGameWindow window = Open();
        var gl = new GlApi(window.GetProcAddress);
        byte[] pixels = new byte[2 * 4 * 2 * 4];
        pixels.AsSpan(0, 32).Fill(200);
        for (int i = 32; i < pixels.Length; i += 16) // Left half 0, right half 100.
        {
            pixels.AsSpan(i + 8, 8).Fill(100);
        }

        using GlTextureArray array = GlTextureArray.Create(gl, 4, 2, 2, 1, pixels);
        Assert.Equal(3, array.MipCount);
        Assert.SequenceEqual(pixels, Read(window, gl, array, 0, 8));
        Assert.SequenceEqual(new byte[] { 200, 200, 200, 200, 200, 200, 200, 200, 0, 0, 0, 0, 100, 100, 100, 100 }, Read(window, gl, array, 1, 2));
        byte[] last = Read(window, gl, array, 2, 1);
        Assert.Equal((byte)200, last[0]);
        Assert.InRange(last[4], 49, 51);

        using GlTextureArray dot = GlTextureArray.Create(gl, 1, 1, 1, 1, [1, 2, 3, 4]);
        Assert.Equal(1, dot.MipCount);
        Assert.Equal(0u, gl.GetError());
    }

    [Test]
    public void CreateChecksItsArgumentsFirst()
    {
        // No OpenGL is reached, so none is needed.
        Assert.Throws<ArgumentOutOfRangeException>(() => GlTextureArray.Create(null!, 0, 4, 1, 1, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => GlTextureArray.Create(null!, 4, 4, 0, 1, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => GlTextureArray.Create(null!, 4, 4, 1, 4, new byte[84]));
        Assert.Throws<ArgumentException>(() => GlTextureArray.Create(null!, 4, 4, 1, 3, new byte[83]));
        Assert.Throws<ArgumentException>(() => GlTextureArray.Create(null!, int.MaxValue, int.MaxValue, int.MaxValue, 1, new byte[4]));
    }

    private static IGameWindow Open() =>
        Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata GL test", Width = 320, Height = 240, Hidden = true });

    /// <summary>One mip of both layers, one after the other.</summary>
    private static byte[] Read(IGameWindow window, GlApi gl, GlTextureArray array, int mip, int pixelsPerLayer)
    {
        var getTexImage = (delegate* unmanaged<uint, int, uint, uint, void*, void>)window.GetProcAddress("glGetTexImage");
        byte[] data = new byte[pixelsPerLayer * 4 * array.Layers];
        gl.BindTexture(GlConst.Texture2DArray, array.Handle);
        fixed (byte* p = data)
        {
            getTexImage(GlConst.Texture2DArray, mip, GlConst.Rgba, GlConst.UnsignedByte, p);
        }

        return data;
    }
}
