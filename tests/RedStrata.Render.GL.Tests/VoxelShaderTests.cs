using System;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Vertex v2 decode and shader source checks (no GL).</summary>
public static class VoxelShaderTests
{
    [Test]
    public static void DecodeMatchesLayout()
    {
        byte[] v = { 16, 3, 9, (byte)(5 | (2 << 3) | 32 | 128), 0x34, 0x12, 0xA7, 0x0B };
        VoxelShaders.DecodedVertex d = VoxelShaders.DecodeVertex(v);
        Assert.Equal(16, d.X);
        Assert.Equal(3, d.Y);
        Assert.Equal(9, d.Z);
        Assert.Equal(5, d.Normal);
        Assert.Equal(2, d.Ao);
        Assert.True(d.Cutout);
        Assert.True(d.Emissive);
        Assert.Equal(0x1234, d.Layer);
        Assert.Equal(7, d.Sky);
        Assert.Equal(10, d.Block);
        Assert.Equal(11, d.Tint);
        Assert.False(d.Turned);
    }

    [Test]
    public static void OverlapIsAPartOfAPixel()
    {
        foreach ((int bits, double pixels) in new[] { (0, 1 / 8.0), (4, 1 / 8.0), (6, 1 / 16.0), (8, 1 / 64.0), (12, 1 / 64.0) })
        {
            Assert.Equal(pixels, VoxelRenderer.OverlapPixels(bits));
        }

        // Ten metres away a picture of 1000 lines is 20 m high at 90 degrees.
        var camera = new Camera(default, 0, 0, Math.PI / 2, 500, 1000);
        Assert.InRange(CameraMatrices.Overlap(camera, 0.5) * 10, 0.00999, 0.01001);
        Assert.InRange(CameraMatrices.Overlap(camera with { OrthoHeight = 40 }, 0.5), 0.01999, 0.02001);
    }

    [Test]
    public static void EncodeDecodeRoundTrip()
    {
        var src = new VoxelShaders.DecodedVertex(1, 2, 3, 7, 3, false, true, 513, 15, 4, 9, Turned: true);
        byte[] buf = new byte[8];
        VoxelShaders.EncodeVertex(buf, src);
        Assert.True(VoxelShaders.DecodeVertex(buf) == src);
    }

    [Test]
    public static void DecodeShortSpanThrows()
    {
        Assert.Throws<ArgumentException>(() => VoxelShaders.DecodeVertex(new byte[7]));
    }

    [Test]
    public static void ShaderSourceDeclaresV2Interface()
    {
        Assert.True(VoxelShaders.FragmentSource.Contains("sampler2DArray"));
        Assert.True(VoxelShaders.FragmentSource.Contains("uniform vec3 uTint[16]"));
        Assert.True(VoxelShaders.FragmentSource.Contains("discard"));
        Assert.True(VoxelShaders.VertexSource.Contains("layout(location = 0) in uvec3 aPos"));
        Assert.True(VoxelShaders.VertexSource.Contains("layout(location = 1) in uint aPacked"));
        Assert.True(VoxelShaders.VertexSource.Contains("layout(location = 2) in uint aLayer"));
        Assert.True(VoxelShaders.VertexSource.Contains("layout(location = 3) in uvec2 aLight"));
    }
}
