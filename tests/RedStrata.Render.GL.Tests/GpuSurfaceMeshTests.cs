using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Scaled surface meshes and the two depth ranges: checks without a context, and pictures on real desktop and ES contexts.</summary>
public sealed unsafe class GpuSurfaceMeshTests
{
    private const int Size = 128;

    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 100_000, FogEnd: 200_000, Daylight: 1);

    [Test]
    public void ContentIsCheckedAndCulledWithoutAllocating()
    {
        GlApi gl = FakeGl.Create();
        using var renderer = new SurfaceRenderer(gl);
        using var atlas = new GlTextureArray(gl, 4, 4, 1, 1);
        using SurfaceMaterial material = SurfaceMaterial.Textured(gl, atlas);
        GpuSurfaceMesh mesh = renderer.CreateMesh();
        using GpuSurfaceMesh empty = renderer.CreateMesh();
        byte[] floor = Floor(-4, -4, 4, 4);

        mesh.SetData(new Double3(-10, 0, 10), 2, floor);
        Assert.Equal(1, mesh.QuadCount);
        Assert.Equal(new Aabb(new Double3(-8, 0, -8), new Double3(8, 0, 8)), mesh.Bounds);

        void Refused(Double3 origin, double scale, byte[] vertices) =>
            Assert.Throws<ArgumentException>(() => mesh.SetData(origin, scale, vertices));
        void OutOfRange(double scale) => Assert.Throws<ArgumentOutOfRangeException>(() => mesh.SetData(default, scale, floor));

        Refused(new Double3(double.NaN, 0, 0), 1, floor);
        Refused(new Double3(0, double.PositiveInfinity, 0), 1, floor);
        Refused(default, 1, new byte[SurfaceVertex.Bytes * 3]);
        Refused(default, 1, new byte[(GpuSurfaceMesh.MaxQuads + 1) * 4 * SurfaceVertex.Bytes]);
        foreach (double scale in new[] { 0, -1, double.NaN, double.PositiveInfinity, GpuSurfaceMesh.MaxScale * 2, GpuSurfaceMesh.MinScale / 2 })
        {
            OutOfRange(scale);
        }

        // A refusal keeps the content.
        Assert.Equal(2.0, mesh.Scale);
        Assert.Equal(new Double3(-10, 0, 10), mesh.Origin);
        Assert.Equal(1, mesh.QuadCount);

        GpuSurfaceMesh[] both = [mesh, empty];
        Assert.Throws<InvalidOperationException>(() => renderer.Draw(material, both));
        var camera = new Camera(new Double3(0, 20, 0), 0, -0.5, 1.2, Size, Size);
        renderer.Begin(camera, Clear);
        mesh.SetData(new Double3(0, 0, 30), 1, floor);
        Assert.Equal(1, renderer.Draw(material, both));
        Assert.Equal(0, renderer.Draw(material, default));
        mesh.SetData(new Double3(0, 0, -30), 1, floor); // behind
        Assert.Equal(0, renderer.Draw(material, both));
        mesh.SetData(new Double3(0, 0, -30), 16, floor); // scaled, it reaches the view
        Assert.Equal(1, renderer.Draw(material, both));

        var away = new Double3(-3_000_000.5, 0, -5_000_000.25);
        mesh.SetData(away + new Double3(0, 0, 30), 1, floor);
        renderer.Begin(camera with { Eye = camera.Eye + away }, Clear);
        Assert.Equal(1, renderer.Draw(material, both));

        FakeGl.Recording = false;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 100; frame++)
        {
            using (FarPass far = FarPass.Begin(gl, camera, 6000))
            {
                renderer.Begin(far.Camera, Clear);
                renderer.Draw(material, both);
            }

            mesh.SetData(away, 8, floor);
            renderer.Begin(camera with { Eye = away + camera.Eye }, Clear);
            renderer.Draw(material, both);
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        FakeGl.Recording = true;

        mesh.SetData(default, 1, default);
        Assert.Equal(0, mesh.QuadCount);
        Assert.Equal(default(Aabb), mesh.Bounds);

        using var other = new SurfaceRenderer(gl);
        using GpuSurfaceMesh foreign = other.CreateMesh();
        Assert.Throws<ArgumentException>(() => renderer.Draw(material, [mesh, foreign]));
        Assert.Throws<ArgumentNullException>(() => renderer.Draw(material, [null!]));
        mesh.Dispose();
        Assert.Throws<ObjectDisposedException>(() => renderer.Draw(material, both));
        Assert.Throws<ObjectDisposedException>(() => mesh.SetData(default, 1, floor));
    }

    [Test]
    public void TheFarPassChecksItsRange()
    {
        GlApi gl = FakeGl.Create();
        var camera = new Camera(default, 0, 0, 1.2, Size, Size) { Far = 300 };
        FarPass far = FarPass.Begin(gl, camera, 6000);
        Assert.Equal(camera with { Near = FarPass.DefaultNear, Far = 6000 }, far.Camera);

        // A parallel view keeps both distances of the camera: its two passes share the depth.
        Camera ortho = camera with { OrthoHeight = 10, Near = 2 };
        using (FarPass flat = FarPass.Begin(gl, ortho, 6000, near: 100))
        {
            Assert.Equal(ortho, flat.Camera);
        }

        foreach ((double end, double start) in new[] { (10.0, 16.0), (double.NaN, 16.0), (double.PositiveInfinity, 16.0), (100.0, 0.0), (100.0, -1.0), (100.0, double.NaN) })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = FarPass.Begin(gl, camera, end, start); });
        }

        default(FarPass).Dispose();
    }

    [Test(Category = "gl")]
    public void DesktopDrawsTwoRanges() => Draws(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsDrawsTwoRanges() => Draws(GraphicsProfile.Es30);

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
            byte[] texels = new byte[4 * 4 * 4];
            for (int i = 0; i < 16; i++)
            {
                texels[i * 4] = texels[i * 4 + 3] = 255;
            }

            using GlTextureArray red = GlTextureArray.Create(gl, 4, 4, 1, 1, texels);
            const string Painted = """
                uniform vec3 paint;
                uniform int mode;
                void surface(in SurfaceIn s, inout SurfaceOut o) {
                    o.emissive = 1.0;
                    o.color = mode == 0 ? paint : vec3(fract(s.uv / 4.0), 0.0);
                }
                """;
            using var colour = new SurfaceMaterial(gl, "painted", Painted);
            using SurfaceMaterial textured = SurfaceMaterial.Textured(gl, red);
            using var renderer = new SurfaceRenderer(gl);
            using var voxels = new VoxelRenderer(gl);
            voxels.SetTextures(red);
            using var sky = new SkyRenderer(gl);
            using var target = new RenderTarget(gl);
            target.Resize(Size, Size);

            using GpuSurfaceMesh a = renderer.CreateMesh();
            using GpuSurfaceMesh b = renderer.CreateMesh();

            byte[] Read()
            {
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                target.End();
                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            void Paint(Camera cam, in RenderEnvironment env, GpuSurfaceMesh mesh, double r, double g, double blue)
            {
                colour.Set("paint", r, g, blue);
                renderer.Begin(cam, env);
                renderer.Draw(colour, new ReadOnlySpan<GpuSurfaceMesh>(in mesh));
            }

            (int, int, int) Pixel(byte[] picture, int x, int y) => (picture[(y * Size + x) * 4], picture[(y * Size + x) * 4 + 1], picture[(y * Size + x) * 4 + 2]);

            // The same ground with other scales and origins: the same picture, uv included.
            var down = new Camera(new Double3(8, 40, 8), 0, -Math.PI / 2, 1.2, Size, Size) { OrthoHeight = 24, FocusDistance = 40 };
            colour.Set("mode", 1);
            byte[] Ground(Double3 origin, double scale, byte[] vertices, Camera cam)
            {
                a.SetData(origin, scale, vertices);
                voxels.BeginFrame(cam, Clear);
                renderer.Begin(cam, Clear);
                renderer.Draw(colour, new ReadOnlySpan<GpuSurfaceMesh>(in a));
                return Read();
            }

            target.Begin();
            byte[] plain = Ground(default, 1, Floor(0, 0, 16, 16), down);
            target.Begin();
            Assert.SequenceEqual(plain, Ground(default, 8, Floor(0, 0, 2, 2), down));
            target.Begin();
            Assert.SequenceEqual(plain, Ground(new Double3(0.5, 0, -1.25), 0.25, Floor(-2, 5, 62, 69), down));
            var away = new Double3(-3072 * 1000, -64, -1024 * 4000);
            target.Begin();
            Assert.SequenceEqual(plain, Ground(away, 8, Floor(0, 0, 2, 2), down with { Eye = down.Eye + away }));
            colour.Set("mode", 0);

            // Walls 4 km away, one metre apart, and nothing flickers as the camera moves. The one behind is drawn first.
            using GpuSurfaceMesh front = renderer.CreateMesh();
            using GpuSurfaceMesh behind = renderer.CreateMesh();
            using GpuSurfaceMesh close = renderer.CreateMesh();
            using GpuSurfaceMesh nearer = renderer.CreateMesh();
            front.SetData(new Double3(0, 0, 4000), 128, Wall(64));   // 16 km wide
            behind.SetData(new Double3(0, 0, 4001), 128, Wall(64));
            close.SetData(new Double3(-2, 0, 300), 1, Wall(20));     // near land, on the screen right of the centre
            nearer.SetData(new Double3(0, 0, 30), 1, Wall(5));       // in the far pass, before the near land
            foreach (bool parallel in new[] { false, true })
            {
                for (int i = 0; i < 12; i++)
                {
                    var cam = new Camera(new Double3(i * 0.013, i * 0.007, i * 0.011), i * 0.0007, i * 0.0005, 1.2, Size, Size);
                    cam = parallel ? cam with { OrthoHeight = 64, Far = 6000 } : cam;
                    target.Begin();
                    voxels.BeginFrame(cam, Clear);
                    using (FarPass far = FarPass.Begin(gl, cam, 6000))
                    {
                        Paint(far.Camera, Clear, behind, 0, 1, 0);
                        Paint(far.Camera, Clear, front, 1, 0, 0);
                    }

                    byte[] walls = Read();
                    for (int y = 0; y < Size; y += 1)
                    {
                        for (int x = 0; x < Size; x += 1)
                        {
                            Assert.Equal((255, 0, 0), Pixel(walls, x, y));
                        }
                    }
                }

                // Perspective: near land covers far land even where the far one is closer, because the depth is cleared between them.
                // Parallel: the depth stays, so a far hill in front of near land hides it.
                var look = new Camera(default, 0, 0, 1.2, Size, Size);
                look = parallel ? look with { OrthoHeight = 64, Far = 6000 } : look;
                target.Begin();
                voxels.BeginFrame(look, Clear);
                using (FarPass far = FarPass.Begin(gl, look, 6000))
                {
                    Paint(far.Camera, Clear, front, 1, 0, 0);
                    Paint(far.Camera, Clear, nearer, 1, 1, 0);
                }

                byte[] before = Read();
                Assert.Equal((255, 255, 0), Pixel(before, 64, 64));
                target.Begin();
                voxels.BeginFrame(look, Clear);
                using (FarPass far = FarPass.Begin(gl, look, 6000))
                {
                    Paint(far.Camera, Clear, front, 1, 0, 0);
                    Paint(far.Camera, Clear, nearer, 1, 1, 0);
                }

                Paint(look, Clear, close, 0, 0, 1);
                byte[] after = Read();
                Assert.Equal(parallel ? (255, 255, 0) : (0, 0, 255), Pixel(after, 66, 64));
                Assert.Equal((255, 0, 0), Pixel(after, 4, 4));

                // Where both lands have the same ground, the near one wins.
                target.Begin();
                voxels.BeginFrame(look, Clear);
                using (FarPass far = FarPass.Begin(gl, look, 6000))
                {
                    Paint(far.Camera, Clear, close, 1, 0, 0);
                }

                Paint(look, Clear, close, 0, 0, 1);
                Assert.Equal((0, 0, 255), Pixel(Read(), 66, 64));
            }

            // A full frame: sky, far ground to 4 km, a section of near land over it. It looks like one pass over the far ground alone,
            // so fog, light and texture have no seam.
            var haze = new RenderEnvironment(0.5f, 0.6f, 0.8f, FogStart: 20, FogEnd: 400, Daylight: 1);
            SurfaceVertex[] section = FloorVertices(0, 0, 16, 16);
            voxels.SetSection(0, 0, 3, default, 0, default, 0, MemoryMarshal.AsBytes(section.AsSpan()), section.Length);
            a.SetData(default, 16, Grid(-64, -4, 64, 124)); // 2 km wide and ahead, in quads of 16 m as the section: fog is per vertex
            foreach (bool parallel in new[] { false, true })
            {
                var cam = new Camera(new Double3(8, 30, 0), 0, -0.6, 1.2, Size, Size);
                cam = parallel ? cam with { Eye = new Double3(8, 90, -60), OrthoHeight = 96, FocusDistance = 108 } : cam;

                byte[] Frame(bool twoPasses)
                {
                    target.Begin();
                    voxels.BeginFrame(cam, haze);
                    sky.Draw(cam, haze, 0.25, red, 0, 0);
                    if (twoPasses)
                    {
                        using (FarPass far = FarPass.Begin(gl, cam, 6000))
                        {
                            renderer.Begin(far.Camera, haze);
                            renderer.Draw(textured, new ReadOnlySpan<GpuSurfaceMesh>(in a));
                        }

                        Assert.Equal(1, voxels.Render(cam, haze, clear: false).Quads);
                    }
                    else
                    {
                        renderer.Begin(cam with { Far = 6000 }, haze);
                        renderer.Draw(textured, new ReadOnlySpan<GpuSurfaceMesh>(in a));
                    }

                    return Read();
                }

                byte[] one = Frame(false);
                byte[] two = Frame(true);
                for (int i = 0; i < one.Length; i++)
                {
                    Assert.True(Math.Abs(one[i] - two[i]) <= 1, $"seam at {i / 4 % Size},{i / 4 / Size} (parallel {parallel}): {one[i]} {two[i]}");
                }

                Assert.True(Pixel(two, 64, 40).Item1 > 130, "the ground is there");
            }

            // New content, then a new context: the same picture.
            a.SetData(default, 8, Floor(0, 0, 2, 2));
            target.Begin();
            byte[] reused = Ground(default, 8, Floor(0, 0, 2, 2), down);
            window.Dispose();
            window = Open();
            gl.RestoreResources();
            target.Begin();
            voxels.BeginFrame(down, Clear);
            renderer.Begin(down, Clear);
            renderer.Draw(colour, new ReadOnlySpan<GpuSurfaceMesh>(in a));
            Assert.SequenceEqual(reused, Read());
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>A quad facing up, in position units of 1 m times the scale, counter-clockwise from above.</summary>
    private static SurfaceVertex[] FloorVertices(int x0, int z0, int x1, int z1)
    {
        SurfaceVertex Corner(int x, int z) => new(Units(x), 0, Units(z), 0, 127, 0, 0, 0x0F);

        return [Corner(x0, z0), Corner(x0, z1), Corner(x1, z1), Corner(x1, z0)];
    }

    private static byte[] Floor(int x0, int z0, int x1, int z1) => MemoryMarshal.AsBytes(FloorVertices(x0, z0, x1, z1).AsSpan()).ToArray();

    /// <summary><see cref="Floor"/> in quads of one unit.</summary>
    private static byte[] Grid(int x0, int z0, int x1, int z1)
    {
        var vertices = new SurfaceVertex[(x1 - x0) * (z1 - z0) * 4];
        int at = 0;
        for (int z = z0; z < z1; z++)
        {
            for (int x = x0; x < x1; x++, at += 4)
            {
                FloorVertices(x, z, x + 1, z + 1).CopyTo(vertices, at);
            }
        }

        return MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray();
    }

    /// <summary>A square in the plane z = 0 seen from -z, 2 * half units wide.</summary>
    private static byte[] Wall(int half)
    {
        SurfaceVertex Corner(int x, int y) => new(Units(x), Units(y), 0, 0, 0, -127, 0, 0x0F);

        SurfaceVertex[] quad = [Corner(half, -half), Corner(-half, -half), Corner(-half, half), Corner(half, half)];
        return MemoryMarshal.AsBytes(quad.AsSpan()).ToArray();
    }

    private static int Units(int metres) => Math.Clamp(metres * SurfaceVertex.UnitsPerMetre, short.MinValue, short.MaxValue);
}
