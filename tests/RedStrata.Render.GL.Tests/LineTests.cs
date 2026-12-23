using System;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Line segments, rsDelta of materials and fog from the focus, on real desktop and ES contexts.</summary>
public sealed unsafe class LineTests
{
    private const int Size = 128;
    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    [Test(Category = "gl")]
    public void DesktopDrawsLines() => Draws(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsDrawsLines() => Draws(GraphicsProfile.Es30);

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

            // Red within half a metre of the spot, else white.
            const string Spot = """
                uniform vec3 spot;
                void surface(in SurfaceIn s, inout SurfaceOut o) {
                    o.emissive = 1.0;
                    o.color = length(rsDelta(s.position, spot)) < 0.5 ? vec3(1.0, 0.0, 0.0) : vec3(1.0);
                }
                """;
            using var material = new SurfaceMaterial(gl, "spot", Spot);
            // The quad lies across the place where positions start again, and the spot is some periods away.
            material.SetPosition("spot", new Double3(2048 - 0.5, -1024, 10 + 4096));
            using var quad = new StaticMesh(gl, MeshTests.Quad(0xFFFFFFFF), [0u, 1u, 2u, 0u, 2u, 3u],
                new Aabb(new Double3(-1, -1, 0), new Double3(1, 1, 0)));
            using var meshes = new MeshRenderer(gl);
            meshes.Prepare(material);
            using var lines = new LineRenderer(gl);
            using var target = new RenderTarget(gl);
            target.Resize(Size, Size);

            // Looking along +z at the plane z = 10, 8 by 8 metres: a metre is 16 pixels and +x is to the left.
            var parallel = new Camera(default, 0, 0, 1.2, Size, Size) { OrthoHeight = 8, FocusDistance = 10 };
            var perspective = new Camera(default, 0, 0, 2 * Math.Atan(0.4), Size, Size) { FocusDistance = 10 };
            const double Up = 0.5 + (1.0 / 32), Down = -0.5 + (1.0 / 32); // the middle of a row of pixels
            Double3[] ends =
            [
                new(-0.9, Up, 10), new(0.9, Up, 10),        // on the surface
                new(-0.9, Down, 10.5), new(0.9, Down, 10.5), // behind it
            ];

            byte[] Picture(Camera cam, RenderEnvironment env)
            {
                target.Begin();
                gl.Viewport(0, 0, Size, Size);
                gl.ClearColor(env.SkyR, env.SkyG, env.SkyB, 1);
                gl.DepthMask(1);
                gl.Clear(GlConst.ColorBufferBit | GlConst.DepthBufferBit);
                meshes.Begin(cam, env);
                meshes.Draw(quad, material, [new MeshInstance(new Double3(0, 0, 10))]);
                lines.Draw(cam, ends, 0x00FF00);
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                target.End();
                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            static (byte, byte, byte) At(byte[] pixels, double x, double y)
            {
                int i = (((int)(64 + (y * 16)) * Size) + (int)(64 - (x * 16))) * 4;
                return (pixels[i], pixels[i + 1], pixels[i + 2]);
            }

            (byte, byte, byte) white = (255, 255, 255), red = (255, 0, 0), green = (0, 255, 0), sky = (0, 0, 102);
            foreach (Camera cam in new[] { parallel, perspective })
            {
                byte[] picture = Picture(cam, Clear);
                Assert.Equal(red, At(picture, -0.3, 0));
                Assert.Equal(red, At(picture, -0.8, 0));
                Assert.Equal(white, At(picture, 0.2, 0));
                Assert.Equal(green, At(picture, 0.3, Up));
                Assert.Equal(white, At(picture, 0.3, Down));
            }

            // The eye is 10 m away, so fog from it hides the quad; fog from the focus does not.
            var near = Clear with { FogStart = 3, FogEnd = 4 };
            Assert.Equal(sky, At(Picture(perspective, near), 0.2, 0));
            Assert.Equal(white, At(Picture(perspective, near with { FogFromFocus = true }), 0.2, 0));
            Assert.Equal(sky, At(Picture(perspective with { FocusDistance = 0 }, near with { FogFromFocus = true }), 0.2, 0));

            byte[] before = Picture(parallel, Clear);
            window.Dispose();
            window = Open();
            gl.RestoreResources();
            target.Resize(Size, Size);
            Assert.SequenceEqual(before, Picture(parallel, Clear));
        }
        finally
        {
            window.Dispose();
        }
    }
}
