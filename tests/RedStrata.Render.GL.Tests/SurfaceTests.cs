using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>The surface lists: their checks, and their picture on real desktop and ES contexts.</summary>
public sealed unsafe class SurfaceTests
{
    private const int Size = 200;
    private const int Metres = 16 * SurfaceVertex.UnitsPerMetre;
    private const byte Sky15 = 0x0F;

    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    /// <summary>Straight down on one section, which fills the picture.</summary>
    private static readonly Camera TopDown = new(new Double3(8, 50, 8), 0, -Math.PI / 2, 1.2, Size, Size)
    {
        OrthoHeight = 16,
        FocusDistance = 50,
    };

    [Test]
    public void ListsMustHoldWholeQuadsOfTheirVertices()
    {
        using var voxels = new VoxelRenderer(FakeGl.Create());
        byte[] quad = new byte[4 * SurfaceVertex.Bytes];
        Assert.Throws<ArgumentException>(() => voxels.SetSection(0, 0, 0, default, 0, default, 0, quad.AsSpan(1), 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => voxels.SetSection(0, 0, 0, default, 0, default, 0, quad, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => voxels.SetSection(0, 0, 0, default, 0, default, 0, quad, -4));
        Assert.Throws<ArgumentException>(() => voxels.SetSection(0, 0, 0, default, 0, default, 0, quad, int.MaxValue - 3));
        Assert.Equal(0, voxels.SectionCount);

        voxels.SetSection(0, 0, 0, default, 0, default, 0, quad, 4);
        Assert.Equal(1, voxels.SectionCount);
        voxels.SetSection(0, 0, 0, default, 0, default, 0, default, 0);
        Assert.Equal(0, voxels.SectionCount);

        // The overload without a surface list replaces the whole section.
        voxels.SetSection(0, 0, 0, default, 0, default, 0, quad, 4);
        voxels.SetSection(0, 0, 0, default, 0, default, 0);
        Assert.Equal(0, voxels.SectionCount);
    }

    private static int s_programs, s_draws;

    [UnmanagedCallersOnly]
    private static nint Nothing() => 0;

    [UnmanagedCallersOnly]
    private static void Succeed(uint id, uint name, int* value) => *value = 1;

    [UnmanagedCallersOnly]
    private static void UseProgram(uint program) => s_programs++;

    [UnmanagedCallersOnly]
    private static void DrawElements(uint mode, int count, uint type, void* indices) => s_draws++;

    [Test]
    public void WithoutASurfaceListThereIsNoProgramSwitchAndNoDraw()
    {
        var gl = new GlApi(static name => name switch
        {
            "glGetShaderiv" or "glGetProgramiv" => (nint)(delegate* unmanaged<uint, uint, int*, void>)&Succeed,
            "glUseProgram" => (nint)(delegate* unmanaged<uint, void>)&UseProgram,
            "glDrawElements" => (nint)(delegate* unmanaged<uint, int, uint, void*, void>)&DrawElements,
            _ => (nint)(delegate* unmanaged<nint>)&Nothing,
        });
        using var voxels = new VoxelRenderer(gl);
        byte[] cubes = new byte[4 * 8];
        voxels.SetSection(0, 0, 0, cubes, 4, default, 0);

        (int Programs, int Draws) Frame()
        {
            (s_programs, s_draws) = (0, 0);
            voxels.Render(TopDown, Clear);
            return (s_programs, s_draws);
        }

        Assert.Equal((1, 1), Frame());
        voxels.SetSection(0, 0, 0, cubes, 4, default, 0, new byte[4 * SurfaceVertex.Bytes], 4);
        Assert.Equal((3, 2), Frame()); // cubes, surfaces, back to the cubes for the translucent pass
        voxels.SetSection(0, 0, 0, cubes, 4, default, 0);
        Assert.Equal((1, 1), Frame());
    }

    [Test(Category = "gl")]
    public void DesktopDrawsSurfaces() => Draws(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsDrawsSurfaces() => Draws(GraphicsProfile.Es30);

    private static void Draws(GraphicsProfile profile)
    {
        IGameWindow Open() => Win32GameWindow.Create(
            new GameWindowOptions { Title = "RedStrata GL test", Width = Size, Height = Size, Hidden = true, Profile = profile });

        IGameWindow window;
        try
        {
            window = Open();
        }
        catch (PlatformNotSupportedException e) when (profile == GraphicsProfile.Es30)
        {
            Console.WriteLine("  SKIP no OpenGL ES 3.0 context: " + e.Message);
            return;
        }

        try
        {
            var gl = new GlApi(name => window.GetProcAddress(name));
            using var voxels = new VoxelRenderer(gl);

            // Layer 0 is red, layer 1 green; layer 2 is white in its first half along u only.
            byte[] texels = new byte[3 * 16 * 16 * 4];
            for (int i = 0; i < 16 * 16; i++)
            {
                texels[i * 4] = 255;
                texels[(16 * 16 + i) * 4 + 1] = 255;
                texels.AsSpan((2 * 16 * 16 + i) * 4, 3).Fill(i % 16 < 8 ? (byte)255 : (byte)0);
            }

            for (int i = 3; i < texels.Length; i += 4)
            {
                texels[i] = 255;
            }

            using GlTextureArray atlas = GlTextureArray.Create(gl, 16, 16, 3, 1, texels);
            voxels.SetTextures(atlas);
            float[] tints = new float[48];
            Array.Fill(tints, 1f);
            tints.AsSpan(6, 3).Fill(0.5f);
            voxels.SetTintPalette(tints);

            byte[] Picture(RenderEnvironment env, int lists = 1)
            {
                Assert.Equal(lists, voxels.Render(TopDown, env).Sections);
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            void Set(params SurfaceVertex[] vertices) => voxels.SetSection(
                0, 0, 0, default, 0, default, 0, MemoryMarshal.AsBytes(vertices.AsSpan()), vertices.Length);

            (int, int, int) Middle(RenderEnvironment env)
            {
                byte[] picture = Picture(env);
                return At(picture, TopDown, new Double3(9.3, 0, 7.1));
            }

            // Layers, the second layer and its share, tint, the placeholder and emissive without any light.
            Set(Floor(layer: 0, emissive: true));
            Assert.Equal((255, 0, 0), Middle(Clear));
            Set(Floor(layer: 1, emissive: true));
            Assert.Equal((0, 255, 0), Middle(Clear));
            Set(Floor(layer: 0, second: 1, blend: 102, emissive: true));
            Assert.Equal((153, 102, 0), Middle(Clear));
            Set(Floor(layer: 1, tint: 2, emissive: true));
            Near((0, 128, 0), Middle(Clear));
            Set(Floor(layer: ushort.MaxValue, emissive: true));
            Assert.Equal((255, 0, 255), Middle(Clear));

            // Lit: by the sky and daylight, and the occlusion of an open corner and of the darkest one.
            Set(Floor(layer: 0, light: Sky15));
            Assert.Equal((255, 0, 0), Middle(Clear));
            Near((10, 0, 0), Middle(Clear with { Daylight = 0 }));
            Set(Floor(layer: 0, light: Sky15, occlusion: 0));
            Near((115, 0, 0), Middle(Clear));

            // One repeat per metre.
            Set(Floor(layer: 2, emissive: true));
            byte[] stripes = Picture(Clear);
            for (int i = 0; i < 16; i++)
            {
                Assert.Equal(255, At(stripes, TopDown, new Double3(i + 0.25, 0, 8.5)).R, $"metre {i}");
                Assert.Equal(0, At(stripes, TopDown, new Double3(i + 0.75, 0, 8.5)).R, $"metre {i}");
            }

            // Positions are 1/256 m from the corner of the section: the western half, half a metre up.
            Set(Floor(layer: 0, emissive: true, width: Metres / 2, height: 128));
            byte[] half = Picture(Clear);
            Assert.Equal((255, 0, 0), At(half, TopDown, new Double3(7.8, 0.5, 8)));
            Assert.Equal((0, 0, 102), At(half, TopDown, new Double3(8.2, 0.5, 8)));

            // The fog of the cubes, round about the focus.
            var foggy = Clear with { FogStart = 3, FogEnd = 6 };
            Set(Floor(layer: 0, emissive: true));
            byte[] fog = Picture(foggy);
            Assert.Equal((255, 0, 0), At(fog, TopDown, new Double3(8.2, 0, 8)));
            Assert.Equal((0, 0, 102), At(fog, TopDown, new Double3(15, 0, 8)));

            // Depth against an opaque cube face one metre up in the same section: the higher one wins although it is drawn first.
            byte[] cube = [0, 1, 0, 0x82, 1, 0, 0, 0, 0, 1, 16, 0x82, 1, 0, 0, 0, 8, 1, 16, 0x82, 1, 0, 0, 0, 8, 1, 0, 0x82, 1, 0, 0, 0];
            SurfaceVertex[] floor = Floor(layer: 0, emissive: true);
            voxels.SetSection(0, 0, 0, cube, 4, default, 0, MemoryMarshal.AsBytes(floor.AsSpan()), 4);
            byte[] both = Picture(Clear, 2);
            Assert.Equal((0, 255, 0), At(both, TopDown, new Double3(4, 1, 8)));
            Assert.Equal((255, 0, 0), At(both, TopDown, new Double3(12, 0, 8)));

            // A new context drops the section; the same upload gives the same picture.
            window.Dispose();
            window = Open();
            gl.RestoreResources();
            Assert.Equal(0, voxels.SectionCount);
            using GlTextureArray again = GlTextureArray.Create(gl, 16, 16, 3, 1, texels);
            voxels.SetTextures(again);
            voxels.SetSection(0, 0, 0, cube, 4, default, 0, MemoryMarshal.AsBytes(floor.AsSpan()), 4);
            Assert.SequenceEqual(both, Picture(Clear, 2));
            voxels.RemoveSection(0, 0, 0);
            Assert.Equal(0u, gl.GetError());
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>A quad facing up from the lowest corner of the section, counter-clockwise from above.</summary>
    private static SurfaceVertex[] Floor(ushort layer, byte light = 0, int occlusion = SurfaceVertex.Open, byte tint = 0,
        byte second = 0, byte blend = 0, bool emissive = false, int width = Metres, int height = 0)
    {
        SurfaceVertex Corner(int x, int z) =>
            new(x, height, z, 0, 127, 0, layer, light, occlusion, tint, second, blend, emissive);

        return [Corner(0, 0), Corner(0, Metres), Corner(width, Metres), Corner(width, 0)];
    }

    /// <summary>The colour of the pixel that shows the point, in a parallel view straight down.</summary>
    private static (int R, int G, int B) At(byte[] pixels, in Camera cam, Double3 point)
    {
        // Rays are parallel, so the pixel of the middle and its neighbours give the mapping.
        cam.ScreenRay(0, 0, out Double3 corner, out _);
        cam.ScreenRay(1, 0, out Double3 right, out _);
        cam.ScreenRay(0, 1, out Double3 down, out _);
        Double3 to = point - corner, x = right - corner, y = down - corner;
        int px = (int)((to.X * x.X + to.Z * x.Z) / (x.X * x.X + x.Z * x.Z));
        int py = (int)((to.X * y.X + to.Z * y.Z) / (y.X * y.X + y.Z * y.Z));
        int i = ((Size - 1 - py) * Size + px) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2]);
    }

    private static void Near((int R, int G, int B) expected, (int R, int G, int B) actual) => Assert.True(
        Math.Abs(expected.R - actual.R) <= 2 && Math.Abs(expected.G - actual.G) <= 2 && Math.Abs(expected.B - actual.B) <= 2,
        $"expected {expected}, got {actual}");
}
