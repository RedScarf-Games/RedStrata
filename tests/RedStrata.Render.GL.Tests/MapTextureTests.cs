using System;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Arrays with one byte for each texel, uploads of rectangles and s.farLand.</summary>
public sealed unsafe class MapTextureTests
{
    private const int Size = 64;
    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    [Test]
    public void BadRectanglesAreRefused()
    {
        GlApi gl = FakeGl.Create();
        using var map = GlTextureArray.CreateSingleChannel(gl, 5, 3, 2);
        Assert.Equal("1 1", $"{map.BytesPerTexel} {map.MipCount}");
        map.Upload(1, 0, new byte[15]);
        Assert.Throws<ArgumentException>(() => map.Upload(1, 0, new byte[60]));

        Assert.Throws<ArgumentOutOfRangeException>(() => map.UploadRect(2, 0, 0, 1, 1, new byte[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => map.UploadRect(-1, 0, 0, 1, 1, new byte[1]));
        foreach ((int x, int y, int width, int height) in new[]
        {
            (-1, 0, 1, 1), (0, -1, 1, 1), (5, 0, 1, 1), (0, 3, 1, 1), (4, 0, 2, 1), (0, 2, 1, 2), (0, 0, 0, 1), (0, 0, 1, 0), (0, 0, -1, -1),
            (1, 0, int.MaxValue, 1), (int.MaxValue, 0, 2, 1), (0, 1, 1, int.MaxValue),
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => map.UploadRect(0, x, y, width, height, new byte[1]));
        }

        Assert.Throws<ArgumentException>(() => map.UploadRect(0, 1, 1, 2, 2, new byte[3]));
        Assert.Throws<ArgumentException>(() => map.UploadRect(0, 1, 1, 2, 2, new byte[16]));
        map.UploadRect(0, 3, 1, 2, 2, new byte[4]);

        using var colors = new GlTextureArray(gl, 4, 4, 1, 1);
        Assert.Equal(4, colors.BytesPerTexel);
        Assert.Throws<ArgumentException>(() => colors.UploadRect(0, 0, 0, 2, 2, new byte[4]));
        colors.UploadRect(0, 2, 2, 2, 2, new byte[16]);

        map.Dispose();
        Assert.Throws<ObjectDisposedException>(() => map.UploadRect(0, 0, 0, 1, 1, new byte[1]));
    }

    [Test(Category = "gl")]
    public void DesktopShowsRectanglesAndFarLand() => Shows(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsShowsRectanglesAndFarLand() => Shows(GraphicsProfile.Es30);

    private static void Shows(GraphicsProfile profile)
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

            // A width that is no multiple of 4, so that rows without gaps are checked too.
            using var map = GlTextureArray.CreateSingleChannel(gl, 5, 3, 2);
            map.UploadRect(0, 1, 1, 3, 2, [10, 20, 30, 40, 50, 60]); // no upload before: zeros around it
            byte[] second = new byte[15];
            second.AsSpan().Fill(7);
            map.Upload(1, 0, second);
            map.UploadRect(1, 4, 0, 1, 3, [101, 102, 103]);

            const string Show = """
                uniform vec3 at;
                void surface(in SurfaceIn s, inout SurfaceOut o) {
                    o.emissive = 1.0;
                    vec4 t = texelFetch(uTex0, ivec3(at), 0);
                    o.color = vec3(t.r, s.farLand ? 1.0 : 0.0, t.g);
                }
                """;
            using var material = new SurfaceMaterial(gl, "show", Show, opaque: true, map);
            using var surfaces = new SurfaceRenderer(gl);
            surfaces.Prepare(material); // the program of far meshes compiles with it too
            using var quad = new StaticMesh(gl, MeshTests.Quad(0xFFFFFFFF), [0u, 1u, 2u, 0u, 2u, 3u],
                new Aabb(new Double3(-1, -1, 0), new Double3(1, 1, 0)));
            using var meshes = new MeshRenderer(gl);
            using var target = new RenderTarget(gl);
            target.Resize(Size, Size);
            var cam = new Camera(default, 0, 0, 1.2, Size, Size) { OrthoHeight = 4, FocusDistance = 10 };

            (byte, byte, byte) Read(int x, int y, int layer, bool far)
            {
                material.Set("at", x, y, layer);
                target.Begin();
                gl.Viewport(0, 0, Size, Size);
                gl.ClearColor(0, 0, 0, 1);
                gl.DepthMask(1);
                gl.Clear(GlConst.ColorBufferBit | GlConst.DepthBufferBit);
                using (FarPass pass = far ? FarPass.Begin(gl, cam, 100) : default)
                {
                    meshes.Begin(far ? pass.Camera : cam, Clear);
                    meshes.Draw(quad, material, [new MeshInstance(new Double3(0, 0, 10))]);
                }

                byte* pixel = stackalloc byte[4];
                gl.ReadPixels(Size / 2, Size / 2, 1, 1, GlConst.Rgba, GlConst.UnsignedByte, pixel);
                target.End();
                Assert.Equal(0u, gl.GetError());
                return (pixel[0], pixel[1], pixel[2]);
            }

            void Check()
            {
                byte[] first = [0, 0, 0, 0, 0, 0, 10, 20, 30, 0, 0, 40, 50, 60, 0];
                for (int i = 0; i < 15; i++)
                {
                    Assert.Equal((first[i], (byte)0, (byte)0), Read(i % 5, i / 5, 0, far: false));
                    Assert.Equal(((byte)(i % 5 == 4 ? 101 + (i / 5) : 7), (byte)0, (byte)0), Read(i % 5, i / 5, 1, far: false));
                }

                Assert.Equal(((byte)10, (byte)255, (byte)0), Read(1, 1, 0, far: true));
                Assert.Equal(((byte)10, (byte)0, (byte)0), Read(1, 1, 0, far: false));
            }

            Check();
            window.Dispose();
            window = Open();
            gl.RestoreResources();
            target.Resize(Size, Size);
            Check();
        }
        finally
        {
            window.Dispose();
        }
    }
}
