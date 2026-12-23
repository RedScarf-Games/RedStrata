using System;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>The fake OpenGL reports 256 layers, the least that ES 3.0 allows.</summary>
public sealed class LayerLimitTests
{
    [Test]
    public void AnArrayUpToTheLimitIsMade()
    {
        GlApi gl = FakeGl.Create();
        using var array = new GlTextureArray(gl, 1, 1, gl.MaxTextureLayers, 1);
        Assert.Equal(256, array.Layers);
    }

    [Test]
    public void MoreLayersThanTheCardHasThrowBeforeAllocation()
    {
        GlApi gl = FakeGl.Create();
        ArgumentOutOfRangeException made = Assert.Throws<ArgumentOutOfRangeException>(() => new GlTextureArray(gl, 16, 16, 257, 1));
        Assert.True(made.Message.Contains("257", StringComparison.Ordinal) && made.Message.Contains("256", StringComparison.Ordinal), made.Message);

        byte[] pixels = new byte[257 * 4];
        Assert.Throws<ArgumentOutOfRangeException>(() => GlTextureArray.Create(gl, 1, 1, 257, 1, pixels));

        // The fake numbers textures from 1: a first name of 1 means neither call above asked for one.
        using var first = new GlTextureArray(gl, 1, 1, 1, 1);
        Assert.Equal(1u, first.Handle);
    }
}
