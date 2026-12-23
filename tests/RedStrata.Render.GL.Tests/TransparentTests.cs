using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Transparent surface materials: checks without a context, and pixels on real desktop and ES contexts.</summary>
public sealed unsafe class TransparentTests
{
    private const int Size = 128;
    private const uint DepthWritemask = 0x0B72;

    private static readonly RenderEnvironment Env = new(0f, 0f, 0f, FogStart: 100_000, FogEnd: 200_000, Daylight: 1);

    /// <summary>The colour of the tint of the instance, or for surfaces by the distance along Z: red near, blue behind it.</summary>
    private const string Glass = """
        uniform float cover;
        void surface(in SurfaceIn s, inout SurfaceOut o) {
            o.emissive = 1.0;
            o.color = s.position.z < 7.0 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 0.0, 1.0);
            o.alpha = cover;
        }
        """;

    private const string Green = """
        void surface(in SurfaceIn s, inout SurfaceOut o) { o.emissive = 1.0; o.color = vec3(0.0, 1.0, 0.0); }
        """;

    /// <summary>Looks along +Z; screen left is +X.</summary>
    private static readonly Camera Eye = new(default, 0, 0, Math.PI / 2, Size, Size);

    [Test]
    public void TransparentDrawsDoNotAllocateAndLandRefusesThem()
    {
        GlApi gl = FakeGl.Create();
        using SurfaceMaterial glass = SurfaceMaterial.Transparent(gl, "glass", Glass);
        Assert.True(glass.IsTransparent);
        using var voxels = new VoxelRenderer(gl);
        Assert.Throws<ArgumentException>(() => voxels.SurfaceMaterial = glass);

        using var surfaces = new SurfaceRenderer(gl);
        using var models = new MeshRenderer(gl);
        using var mesh = new StaticMesh(gl, MeshTests.Quad(0xFFFFFFFF), [0, 1, 2, 0, 2, 3],
            new Aabb(new Double3(-1, -1, 0), new Double3(1, 1, 0)));
        using GpuSurfaceMesh a = surfaces.CreateMesh();
        using GpuSurfaceMesh b = surfaces.CreateMesh();
        using GpuSurfaceMesh empty = surfaces.CreateMesh();
        a.SetData(new Double3(0, 0, 6), 1, Wall(-2, 2));
        b.SetData(new Double3(0, 0, 8), 1, Wall(-2, 2));
        GpuSurfaceMesh[] list = [a, empty, b];
        MeshInstance[] instances = [new(new Double3(0, 0, 6)), new(new Double3(0, 0, 8)), new(new Double3(0, 0, -8))];

        FakeGl.Recording = false;
        long before = 0;
        for (int frame = 0; frame < 101; frame++)
        {
            if (frame == 1)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
            }

            surfaces.Begin(Eye, Env);
            Assert.Equal(2, surfaces.Draw(glass, list));
            models.Begin(Eye, Env);
            Assert.Equal(2, models.Draw(mesh, glass, instances));
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        FakeGl.Recording = true;
    }

    [Test(Category = "gl")]
    public void DesktopBlends() => Blends(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsBlends() => Blends(GraphicsProfile.Es30);

    private static void Blends(GraphicsProfile profile)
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

        try
        {
            var gl = new GlApi(name => window.GetProcAddress(name));
            using var voxels = new VoxelRenderer(gl);
            using var target = new RenderTarget(gl);
            target.Resize(Size, Size);
            using SurfaceMaterial glass = SurfaceMaterial.Transparent(gl, "glass", Glass);
            using var green = new SurfaceMaterial(gl, "green", Green, opaque: true);
            using var surfaces = new SurfaceRenderer(gl);
            using var models = new MeshRenderer(gl);
            using GpuSurfaceMesh ground = surfaces.CreateMesh();
            using GpuSurfaceMesh hill = surfaces.CreateMesh();
            using GpuSurfaceMesh near = surfaces.CreateMesh();
            using GpuSurfaceMesh far = surfaces.CreateMesh();
            ground.SetData(new Double3(0, 0, 10), 1, Wall(-20, 20));
            hill.SetData(new Double3(0, 0, 5), 1, Wall(1, 20));     // the left of the picture
            near.SetData(new Double3(0, 0, 6), 1, Wall(-20, 20));
            far.SetData(new Double3(0, 0, 8), 1, Wall(-20, 20));

            byte[] Picture(Camera cam, RenderEnvironment env, Action draw)
            {
                target.Begin();
                voxels.BeginFrame(cam, env);
                surfaces.Begin(cam, env);
                draw();
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                target.End();
                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            void Draw(SurfaceMaterial material, params GpuSurfaceMesh[] meshes) => surfaces.Draw(material, meshes);

            void Is(byte[] picture, int x, int r, int g, int b)
            {
                int at = ((Size / 2 * Size) + x) * 4;
                Assert.True(Math.Abs(picture[at] - r) <= 2 && Math.Abs(picture[at + 1] - g) <= 2 && Math.Abs(picture[at + 2] - b) <= 2
                    && picture[at + 3] == 255,
                    $"Pixel {x} is {picture[at]} {picture[at + 1]} {picture[at + 2]} {picture[at + 3]}, not {r} {g} {b} 255.");
            }

            void StateRestored()
            {
                int write;
                gl.GetIntegerv(DepthWritemask, &write);
                Assert.Equal(1, write);
                Assert.Equal(0, (int)gl.IsEnabled(GlConst.Blend));
            }

            const int Left = Size / 8, Right = Size * 7 / 8;
            glass.Set("cover", 0.5);

            // Over land, and hidden behind the hill on the left.
            byte[] one = Picture(Eye, Env, () =>
            {
                Draw(green, ground, hill);
                Draw(glass, near);
                StateRestored();
            });
            Is(one, Right, 128, 127, 0);
            Is(one, Left, 0, 255, 0);

            // Two layers, in whatever order they are listed: blue first, then red over it.
            foreach (GpuSurfaceMesh[] order in new[] { new[] { near, far }, new[] { far, near } })
            {
                byte[] two = Picture(Eye, Env, () =>
                {
                    Draw(green, ground);
                    Draw(glass, order);
                });
                Is(two, Right, 128, 64, 64);
            }

            // The same with instances of a mesh, which also shows that the depth is not written by the first of them.
            using var quad = new StaticMesh(gl, MeshTests.Quad(0xFFFFFFFF), [0, 1, 2, 0, 2, 3],
                new Aabb(new Double3(-1, -1, 0), new Double3(1, 1, 0)));
            MeshInstance red = new(new Double3(0, 0, 6), Scale: 20), blue = new(new Double3(0, 0, 8), Scale: 20);
            foreach (MeshInstance[] order in new[] { new[] { red, blue }, new[] { blue, red } })
            {
                byte[] two = Picture(Eye, Env, () =>
                {
                    Draw(green, ground, hill);
                    models.Begin(Eye, Env);
                    Assert.Equal(2, models.Draw(quad, glass, order));
                    StateRestored();
                });
                Is(two, Right, 128, 64, 64);
                Is(two, Left, 0, 255, 0);
            }

            // Light and fog are those of an opaque material: with alpha 1 the two give the same picture.
            var dim = new RenderEnvironment(0.3f, 0.5f, 0.7f, FogStart: 2, FogEnd: 14, Daylight: 0.6f);
            const string Lit = "void surface(in SurfaceIn s, inout SurfaceOut o) { o.color = vec3(0.8, 0.4, 0.2); }";
            using var solid = new SurfaceMaterial(gl, "lit", Lit, opaque: true);
            using SurfaceMaterial clear = SurfaceMaterial.Transparent(gl, "lit glass", Lit);
            Assert.SequenceEqual(Picture(Eye, dim, () => Draw(solid, near)), Picture(Eye, dim, () => Draw(clear, near)));

            // Both ranges: far glass over far land, the near land over both. A parallel view draws the far glass last.
            using GpuSurfaceMesh distantGround = surfaces.CreateMesh();
            using GpuSurfaceMesh distantGlass = surfaces.CreateMesh();
            distantGround.SetData(new Double3(0, 0, 200), 8, Wall(-50, 50));
            distantGlass.SetData(new Double3(0, 0, 150), 8, Wall(-50, 50));
            foreach (bool parallel in new[] { false, true })
            {
                Camera cam = parallel ? Eye with { OrthoHeight = 12, Far = 300 } : Eye;
                void InFar(SurfaceMaterial material, GpuSurfaceMesh mesh)
                {
                    using (FarPass range = FarPass.Begin(gl, cam, 1000))
                    {
                        surfaces.Begin(range.Camera, Env);
                        Draw(material, mesh);
                    }

                    surfaces.Begin(cam, Env);
                }

                byte[] both = Picture(cam, Env, () =>
                {
                    InFar(green, distantGround);
                    if (!parallel)
                    {
                        InFar(glass, distantGlass);
                    }

                    Draw(green, hill);
                    if (parallel)
                    {
                        InFar(glass, distantGlass);
                    }

                    StateRestored();
                });
                Is(both, Right, 0, 127, 128);
                Is(both, Left, 0, 255, 0);
            }
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>A wall in the plane of its origin from x0 to x1 and as high as it is wide around 0, seen from -Z. In units of the mesh.</summary>
    private static byte[] Wall(int x0, int x1)
    {
        int half = Math.Max(Math.Abs(x0), Math.Abs(x1));
        static SurfaceVertex Corner(int x, int y) =>
            new(x * SurfaceVertex.UnitsPerMetre, y * SurfaceVertex.UnitsPerMetre, 0, 0, 0, -127, 0, 0x0F);

        SurfaceVertex[] quad = [Corner(x1, -half), Corner(x0, -half), Corner(x0, half), Corner(x1, half)];
        return MemoryMarshal.AsBytes(quad.AsSpan()).ToArray();
    }
}
