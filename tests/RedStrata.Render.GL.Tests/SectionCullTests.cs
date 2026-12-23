using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Which sections are drawn at the edge of the picture.</summary>
public sealed unsafe class SectionCullTests
{
    private const int Size = 128;
    private const int Unit = SurfaceVertex.UnitsPerMetre;
    private static readonly RenderEnvironment Night = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    /// <summary>A white emissive floor of one section at its height 0, facing up.</summary>
    private static readonly byte[] Cubes =
        [0, 0, 0, 0x82, 0, 0, 0, 0, 0, 0, 16, 0x82, 0, 0, 0, 0, 16, 0, 16, 0x82, 0, 0, 0, 0, 16, 0, 0, 0x82, 0, 0, 0, 0];

    [Test(Category = "gl")]
    public void SlopesOutsideTheirSectionAreDrawn()
    {
        using IDesktopWindow window = Open();
        var gl = new GlApi(window.GetProcAddress);
        using var voxels = new VoxelRenderer(gl);
        using GlTextureArray atlas = White(gl);
        voxels.SetTextures(atlas);

        // The highest and the lowest land that a slope of the section can have, as walls that face the camera.
        voxels.SetSection(0, 0, 0, Cubes, 4, default, 0, MemoryMarshal.AsBytes(Walls().AsSpan()), 8);
        foreach (bool parallel in new[] { false, true })
        {
            // The picture ends just above the section, or just below it. Nearly a metre of land is in it, and nothing of the cubes.
            foreach ((double eye, int sections) in new[] { (17.0, 1), (-1.0, 1), (18.6, 0), (-2.6, 0), (8.0, 2) })
            {
                var camera = new Camera(new Double3(8, eye, -4), 0, 0, 2 * Math.Atan(0.045), Size, Size) { OrthoHeight = parallel ? 1.8 : 0 };
                string what = $"eye at {eye}, parallel {parallel}";
                Assert.Equal(sections, voxels.Render(camera, Night).Sections, what);
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                int land = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    land += pixels[i] > 200 ? 1 : 0;
                }

                Assert.True(sections != 1 || land > Size * Size / 3, $"{what}: {land} pixels of land");
                Assert.True(sections != 0 || land == 0, $"{what}: {land} pixels of land");
            }
        }

        Assert.Equal(0u, gl.GetError());
    }

    [Test(Category = "gl")]
    public void CubesAreCulledByTheirExactSection()
    {
        using IDesktopWindow window = Open();
        var gl = new GlApi(window.GetProcAddress);
        using var voxels = new VoxelRenderer(gl);
        const int count = 5;
        for (int i = 0; i < count * count * count; i++)
        {
            voxels.SetSection((i % count) - 2, (i / count % count) - 2, (i / (count * count)) - 2, Cubes, 4, Cubes, 4);
        }

        var random = new Random(3);
        int some = 0;
        for (int n = 0; n < 400; n++)
        {
            var eye = new Double3((random.NextDouble() - 0.5) * 120, (random.NextDouble() - 0.5) * 120, (random.NextDouble() - 0.5) * 120);
            var camera = new Camera(eye, random.NextDouble() * 6.28, (random.NextDouble() - 0.5) * 3, 0.3 + random.NextDouble(), Size, Size)
            {
                OrthoHeight = n % 2 == 0 ? 0 : 5 + (random.NextDouble() * 40),
            };
            Frustum frustum = Frustum.FromViewProjection(Mat4.Multiply(CameraMatrices.Projection(camera), CameraMatrices.View(camera)));
            int expected = 0;
            for (int i = 0; i < count * count * count; i++)
            {
                (float x, float y, float z) = ((float)((((i % count) - 2) * 16) - eye.X), (float)((((i / count % count) - 2) * 16) - eye.Y), (float)((((i / (count * count)) - 2) * 16) - eye.Z));
                expected += frustum.IntersectsBox(x, y, z, x + 16, y + 16, z + 16) ? 2 : 0; // the opaque and the translucent list
            }

            Assert.Equal(expected, voxels.Render(camera, Night).Sections, $"camera {n}");
            some += expected is > 0 and < 2 * count * count * count ? 1 : 0;
        }

        Assert.True(some > 200, $"{some} pictures with some of the sections");
    }

    private static SurfaceVertex[] Walls()
    {
        var walls = new SurfaceVertex[8];
        for (int i = 0; i < 8; i++)
        {
            (int low, int high) = i < 4 ? ((15 * Unit) + 128, (16 * Unit) + 255) : (-255, 128);
            (int x, int y) = (i % 4) switch { 0 => (0, low), 1 => (0, high), 2 => (16 * Unit, high), _ => (16 * Unit, low) };
            walls[i] = new SurfaceVertex(x, y, 4 * Unit, 0, 0, -127, 0, 0x0F, emissive: true);
        }

        return walls;
    }

    private static IDesktopWindow Open() => Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata GL test", Width = Size, Height = Size, Hidden = true });

    private static GlTextureArray White(GlApi gl)
    {
        byte[] white = new byte[16 * 16 * 4];
        Array.Fill(white, (byte)255);
        return GlTextureArray.Create(gl, 16, 16, 1, 1, white);
    }
}
