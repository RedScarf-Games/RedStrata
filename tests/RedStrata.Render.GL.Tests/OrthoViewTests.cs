using System;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Parallel views and views far from the origin, on real desktop and ES contexts.</summary>
public sealed unsafe class OrthoViewTests
{
    private const int Size = 200;

    /// <summary>A white emissive floor of one section at its height 0, facing up.</summary>
    private static readonly byte[] Floor =
        [0, 0, 0, 0x82, 0, 0, 0, 0, 0, 0, 16, 0x82, 0, 0, 0, 0, 16, 0, 16, 0x82, 0, 0, 0, 0, 16, 0, 0, 0x82, 0, 0, 0, 0];

    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    private static readonly Camera TopDown = new(new Double3(8, 50, 8), 0.3, -Math.PI / 2, 1.2, Size, Size)
    {
        OrthoHeight = 32,
        FocusDistance = 50,
    };

    [Test(Category = "gl")]
    public void DesktopDrawsParallelViews() => Draws(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsDrawsParallelViews() => Draws(GraphicsProfile.Es30);

    private static void Draws(GraphicsProfile profile)
    {
        IGameWindow window;
        try
        {
            window = Win32GameWindow.Create(
                new GameWindowOptions { Title = "RedStrata GL test", Width = Size, Height = Size, Hidden = true, Profile = profile });
        }
        catch (PlatformNotSupportedException e) when (profile == GraphicsProfile.Es30)
        {
            Console.WriteLine("  SKIP no OpenGL ES 3.0 context: " + e.Message);
            return;
        }

        using (window)
        {
            var gl = new GlApi(window.GetProcAddress);
            using var voxels = new VoxelRenderer(gl);
            using var sky = new SkyRenderer(gl);
            byte[] white = new byte[16 * 16 * 4 * 2];
            Array.Fill(white, (byte)255);
            using GlTextureArray atlas = GlTextureArray.Create(gl, 16, 16, 2, 1, white);
            voxels.SetTextures(atlas);
            voxels.SetSection(0, 0, 0, Floor, 4, default, 0);

            byte[] Picture(Camera cam, RenderEnvironment env, int expectedSections = 1)
            {
                voxels.BeginFrame(cam, env);
                sky.Draw(cam, env, 0.25, atlas, 0, 1);
                Assert.Equal(expectedSections, voxels.Render(cam, env, clear: false).Sections);
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            // Every pixel shows what its line of sight meets: the floor or the plain sky colour, without sun or gradient.
            byte[] picture = Picture(TopDown, Clear);
            for (int py = 2; py < Size; py += 5)
            {
                for (int px = 2; px < Size; px += 5)
                {
                    Double3 hit = OnFloor(TopDown, px + 0.5, py + 0.5);
                    double inside = Math.Min(Math.Min(hit.X, 16 - hit.X), Math.Min(hit.Z, 16 - hit.Z));
                    if (Math.Abs(inside) > 0.3)
                    {
                        Assert.Equal(inside > 0 ? 255 : 0, (int)Red(picture, px, py), $"pixel {px} {py}");
                        Assert.Equal(inside > 0 ? 255 : 102, (int)Blue(picture, px, py), $"pixel {px} {py}");
                    }
                }
            }

            // Fog is round about the focus, although the floor has its corners far outside of it. The eye distance does not count.
            var foggy = Clear with { FogStart = 3, FogEnd = 6 };
            byte[] fog = Picture(TopDown, foggy);
            Assert.Equal(255, (int)Red(fog, 100, 100));
            Assert.Equal(0, (int)Red(fog, 100 + 44, 100));
            Assert.True(Red(fog, 100 + 28, 100) is > 60 and < 200);
            Assert.Equal(255, (int)Red(Picture(TopDown with { FocusDistance = 0 }, foggy), 100 + 44, 100));

            // Off the view: culled.
            Picture(TopDown with { Eye = new Double3(60, 50, 8) }, Clear, 0);

            // A million chunks from the origin the picture is the same, in both kinds of view.
            const int Chunk = 1_000_000;
            var shift = new Double3(Chunk * 16.0, 0, -Chunk * 16.0);
            var slanted = new Camera(new Double3(-6.25, 9.5, -3.75), 0.8, -0.6, 1.2, Size, Size);
            var parallel = slanted with { OrthoHeight = 24 };
            byte[] near = Picture(slanted, foggy with { FogStart = 12, FogEnd = 30 });
            byte[] nearParallel = Picture(parallel, Clear);
            voxels.Clear();
            voxels.SetSection(Chunk, 0, -Chunk, Floor, 4, default, 0);
            Assert.SequenceEqual(near, Picture(slanted with { Eye = slanted.Eye + shift }, foggy with { FogStart = 12, FogEnd = 30 }));
            Assert.SequenceEqual(nearParallel, Picture(parallel with { Eye = parallel.Eye + shift }, Clear));
        }
    }

    private static Double3 OnFloor(in Camera cam, double px, double py)
    {
        cam.ScreenRay(px, py, out Double3 origin, out Double3 direction);
        return origin + (direction * (-origin.Y / direction.Y));
    }

    private static byte Red(byte[] pixels, int x, int y) => pixels[((Size - 1 - y) * Size + x) * 4];

    private static byte Blue(byte[] pixels, int x, int y) => pixels[((Size - 1 - y) * Size + x) * 4 + 2];
}
