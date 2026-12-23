using System;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Real GL test of the off-screen render target (in a hidden window).</summary>
public sealed unsafe class RenderTargetTests
{
    [Test(Category = "gl")]
    public void ClearResizeReadBackAndDispose()
    {
        using IGameWindow window = Win32GameWindow.Create(
            new GameWindowOptions { Title = "RedStrata GL test", Width = 320, Height = 240, Hidden = true });
        GlApi gl = new(window.GetProcAddress);

        RenderTarget target = new(gl);
        try
        {
            Assert.Equal(0, target.Width);
            Assert.Equal(0u, target.TextureHandle);
            Assert.Throws<InvalidOperationException>(() => target.Begin());

            Assert.True(target.Resize(64, 32));
            uint texture = target.TextureHandle;
            Assert.NotEqual(0u, texture);
            ClearAndCheck(gl, target, 64, 32, 255, 0, 0);

            Assert.True(target.Resize(17, 48));
            Assert.Equal(texture, target.TextureHandle);
            ClearAndCheck(gl, target, 17, 48, 0, 255, 255);

            Assert.False(target.Resize(1 << 24, 1));
            Assert.Equal(0, target.Width);
            Assert.Equal(0u, target.TextureHandle);
            Assert.True(target.Resize(8, 8));
            ClearAndCheck(gl, target, 8, 8, 0, 0, 255);

            Assert.Equal(0u, gl.GetError());
        }
        finally
        {
            target.Dispose();
        }

        target.Dispose();
        Assert.Equal(0u, target.TextureHandle);
        Assert.Throws<ObjectDisposedException>(() => target.Resize(8, 8));
        Assert.Equal(0u, gl.GetError());
    }

    [Test(Category = "gl")]
    public void MultisampledTargetResolvesIntoTheTexture()
    {
        using IGameWindow window = Win32GameWindow.Create(
            new GameWindowOptions { Title = "RedStrata GL test", Width = 320, Height = 240, Hidden = true });
        GlApi gl = new(window.GetProcAddress);
        using RenderTarget target = new(gl, samples: 4);
        Assert.True(target.Resize(32, 16));

        target.Begin();
        int samples;
        gl.GetIntegerv(0x80A9, &samples); // GL_SAMPLES of the framebuffer being drawn into
        target.End();
        Assert.True(samples > 1, "samples " + samples);

        ClearAndCheck(gl, target, 32, 16, 0, 255, 0);
        Assert.True(target.Resize(8, 24));
        ClearAndCheck(gl, target, 8, 24, 255, 0, 255);
        Assert.Equal(0u, gl.GetError());
    }

    private static void ClearAndCheck(GlApi gl, RenderTarget target, int width, int height, byte r, byte g, byte b)
    {
        Assert.Equal(width, target.Width);
        Assert.Equal(height, target.Height);

        target.Begin();
        gl.ClearColor(r / 255f, g / 255f, b / 255f, 1f);
        gl.Clear(GlConst.ColorBufferBit);
        target.End();

        // Read the texture itself (for a multisampled target, the resolved picture) through a framebuffer of our own.
        uint framebuffer;
        gl.GenFramebuffers(1, &framebuffer);
        gl.BindFramebuffer(GlConst.Framebuffer, framebuffer);
        gl.FramebufferTexture2D(GlConst.Framebuffer, GlConst.ColorAttachment0, GlConst.Texture2D, target.TextureHandle, 0);
        byte[] pixels = new byte[width * height * 4];
        fixed (byte* data = pixels)
        {
            gl.ReadPixels(0, 0, width, height, GlConst.Rgba, GlConst.UnsignedByte, data);
        }

        gl.BindFramebuffer(GlConst.Framebuffer, 0);
        gl.DeleteFramebuffers(1, &framebuffer);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            Assert.Equal(r, pixels[i]);
            Assert.Equal(g, pixels[i + 1]);
            Assert.Equal(b, pixels[i + 2]);
            Assert.Equal((byte)255, pixels[i + 3]);
        }
    }
}
