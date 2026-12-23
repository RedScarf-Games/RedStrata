using System;
using System.Buffers.Binary;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Static meshes: their checks, culling without a context, and pictures on real desktop and ES contexts.</summary>
public sealed unsafe class MeshTests
{
    private const int Size = 128;
    private const uint Opaque = 0xFFFFFFFF;

    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    private static readonly Aabb QuadBounds = new(new Double3(-1, -1, 0), new Double3(1, 1, 0));

    private static readonly uint[] QuadIndices = [0, 1, 2, 0, 2, 3];

    [Test]
    public void BadMeshesAreRefused()
    {
        GlApi gl = FakeGl.Create();
        byte[] quad = Quad(Opaque);
        using (var mesh = new StaticMesh(gl, quad, QuadIndices, QuadBounds))
        {
            Assert.Equal(4, mesh.VertexCount);
            Assert.Equal(6, mesh.IndexCount);
        }

        void Refused(byte[] vertices, uint[] indices, Aabb bounds) =>
            Assert.Throws<ArgumentException>(() => new StaticMesh(gl, vertices, indices, bounds));

        Refused([], QuadIndices, QuadBounds);
        Refused(new byte[(4 * StaticMesh.VertexStride) - 1], QuadIndices, QuadBounds);
        foreach (int at in new[] { 16, 20 })
        {
            foreach (float uv in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                byte[] bad = Quad(Opaque);
                BinaryPrimitives.WriteSingleLittleEndian(bad.AsSpan((2 * StaticMesh.VertexStride) + at), uv);
                Refused(bad, QuadIndices, QuadBounds);
            }
        }
        Refused(new byte[(StaticMesh.MaxVertices + 1) * StaticMesh.VertexStride], QuadIndices, QuadBounds);
        Refused(quad, [], QuadBounds);
        Refused(quad, [0, 1], QuadBounds);
        Refused(quad, new uint[StaticMesh.MaxIndices + 2], QuadBounds);
        Refused(quad, [0, 1, 4], QuadBounds);
        Refused(quad, [0, 1, uint.MaxValue], QuadBounds);
        Refused(quad, QuadIndices, new Aabb(new Double3(1, 1, 0), new Double3(-1, -1, 0)));
        Refused(quad, QuadIndices, new Aabb(new Double3(double.NaN, -1, 0), new Double3(1, 1, 0)));
        Refused(quad, QuadIndices, new Aabb(new Double3(-1, -1, 0), new Double3(double.PositiveInfinity, 1, 0)));
        Refused(quad, QuadIndices, new Aabb(new Double3(-0.5, -1, 0), new Double3(1, 1, 0)));
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            byte[] broken = Quad(Opaque);
            BinaryPrimitives.WriteSingleLittleEndian(broken.AsSpan(3 * StaticMesh.VertexStride + 8), bad);
            Refused(broken, QuadIndices, QuadBounds);
        }
    }

    [Test]
    public void DrawsAreCheckedAndCulledWithoutAllocating()
    {
        GlApi gl = FakeGl.Create();
        using var atlas = new GlTextureArray(gl, 4, 4, 1, 1);
        using SurfaceMaterial material = SurfaceMaterial.Textured(gl, atlas);
        var mesh = new StaticMesh(gl, Quad(Opaque), QuadIndices, QuadBounds);
        using var renderer = new MeshRenderer(gl);
        MeshInstance[] one = [new(new Double3(0, 0, 10))];
        Assert.Throws<InvalidOperationException>(() => renderer.Draw(mesh, material, one));

        var perspective = new Camera(default, 0, 0, 1.2, Size, Size);
        var flat = perspective with { OrthoHeight = 8, FocusDistance = 10 };
        MeshInstance[] spread =
        [
            new(new Double3(0, 0, 10)),
            new(new Double3(0, 0, -10)),            // behind
            new(new Double3(30, 0, 10)),            // to the side
            new(new Double3(0, -30, 10)),           // below
            new(new Double3(5.2, 0, 10)),           // out of the ortho box, unless it is large
            new(new Double3(5.2, 0, 10), Scale: 2),
            new(new Double3(0, 0, 10), Scale: 0),   // hidden
            default,
        ];
        renderer.Begin(flat, Clear);
        Assert.Equal(2, renderer.Draw(mesh, material, spread));
        Assert.Equal(0, renderer.Draw(mesh, material, default));
        renderer.Begin(perspective, Clear);
        Assert.Equal(3, renderer.Draw(mesh, material, spread));

        // The same places seen from far away and from negative coordinates.
        var far = new Double3(-3_000_000.25, 90, -5_000_000.75);
        var moved = new MeshInstance[spread.Length];
        for (int i = 0; i < spread.Length; i++)
        {
            moved[i] = spread[i] with { Position = spread[i].Position + far };
        }

        renderer.Begin(flat with { Eye = far }, Clear);
        Assert.Equal(2, renderer.Draw(mesh, material, moved));

        foreach (MeshInstance bad in new MeshInstance[]
        {
            new(new Double3(double.NaN, 0, 0)),
            new(new Double3(0, double.PositiveInfinity, 0)),
            new(default, Yaw: double.NaN),
            new(default, Scale: -1),
            new(default, Scale: double.PositiveInfinity),
        })
        {
            Assert.Throws<ArgumentException>(() => renderer.Draw(mesh, material, [one[0], bad]));
        }

        renderer.Begin(flat, Clear);
        var many = new MeshInstance[MeshRenderer.MaxInstances + 1];
        Array.Fill(many, one[0]);
        Assert.Throws<ArgumentException>(() => renderer.Draw(mesh, material, many));
        Assert.Equal(1000, renderer.Draw(mesh, material, many.AsSpan(0, 1000)));

        FakeGl.Recording = false;
        renderer.Draw(mesh, material, spread);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 100; frame++)
        {
            renderer.Begin(flat, Clear);
            renderer.Draw(mesh, material, spread);
            renderer.Draw(mesh, material, many.AsSpan(0, 1000));
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        FakeGl.Recording = true;

        foreach ((int first, int count) in new[] { (-3, 3), (1, 3), (6, 3), (0, 0), (0, 2), (0, -3), (0, 9), (3, 6), (int.MaxValue, 3), (3, int.MaxValue) })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => renderer.Draw(mesh, material, one, first, count));
        }

        Assert.Equal(1, renderer.Draw(mesh, material, one, 3, 3));

        GlApi other = FakeGl.Create();
        using var foreign = new StaticMesh(other, Quad(Opaque), QuadIndices, QuadBounds);
        Assert.Throws<ArgumentException>(() => renderer.Draw(foreign, material, one));
        mesh.Dispose();
        Assert.Throws<ObjectDisposedException>(() => renderer.Draw(mesh, material, one));
    }

    [Test(Category = "gl")]
    public void DesktopDrawsMeshes() => Draws(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsDrawsMeshes() => Draws(GraphicsProfile.Es30);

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

            // One layer: red.
            byte[] texels = new byte[4 * 4 * 4];
            for (int i = 0; i < 16; i++)
            {
                texels[i * 4] = texels[i * 4 + 3] = 255;
            }

            using GlTextureArray red = GlTextureArray.Create(gl, 4, 4, 1, 1, texels);
            const string Tinted = """
                uniform int mode;
                void surface(in SurfaceIn s, inout SurfaceOut o) {
                    o.emissive = 1.0;
                    if (mode == 0) o.color = s.tint;
                    else if (mode == 1) o.color = vec3(s.uv, float(s.layer + s.second) + s.blend);
                    else if (mode == 2) { o.color = vec3(1.0); o.emissive = 0.0; }
                    else o.color = vec3(fract(s.uv), 0.0);
                }
                """;
            using var tinted = new SurfaceMaterial(gl, "tinted", Tinted);
            using SurfaceMaterial textured = SurfaceMaterial.Textured(gl, red);
            using SurfaceMaterial triplanar = SurfaceMaterial.Triplanar(gl, red, 2);
            using var quad = new StaticMesh(gl, Quad(Opaque), QuadIndices, QuadBounds);
            using var grey = new StaticMesh(gl, Quad(0xFF808080), QuadIndices, QuadBounds);
            using var hole = new StaticMesh(gl, Quad(0x00FFFFFF), QuadIndices, QuadBounds);
            using var renderer = new MeshRenderer(gl);
            using var target = new RenderTarget(gl);
            target.Resize(Size, Size);

            // Looking along +z at the plane z = 10, 8 by 8 metres: a metre is 16 pixels and +x is to the left.
            var camera = new Camera(default, 0, 0, 1.2, Size, Size) { OrthoHeight = 8, FocusDistance = 10 };
            var ahead = new MeshInstance(new Double3(0, 0, 10));

            byte[] Picture(in Camera cam, in RenderEnvironment env, StaticMesh mesh, SurfaceMaterial material, params MeshInstance[] instances)
            {
                target.Begin();
                gl.Viewport(0, 0, Size, Size);
                gl.ClearColor(0, 0, 0, 1);
                gl.DepthMask(1);
                gl.Clear(GlConst.ColorBufferBit | GlConst.DepthBufferBit);
                renderer.Begin(cam, env);
                renderer.Draw(mesh, material, instances);
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                target.End();
                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            (int, int, int) Pixel(byte[] picture, int x, int y) => (picture[(y * Size + x) * 4], picture[(y * Size + x) * 4 + 1], picture[(y * Size + x) * 4 + 2]);

            (int, int, int) Middle(StaticMesh mesh, SurfaceMaterial material, MeshInstance instance) =>
                Pixel(Picture(camera, Clear, mesh, material, instance), 66, 66);

            (int, int, int) black = (0, 0, 0);

            // Vertex colour times instance tint.
            Assert.Equal((255, 128, 0), Middle(quad, tinted, ahead with { Tint = 0xFF8000 }));
            Assert.Equal((128, 64, 0), Middle(grey, tinted, ahead with { Tint = 0xFF8000 }));
            Assert.Equal(black, Middle(hole, tinted, ahead)); // vertex alpha cuts out

            // Where the instances are, and how large: two of 2 m, then one of them scaled.
            byte[] two = Picture(camera, Clear, quad, tinted, new MeshInstance(new Double3(2, 0, 10)), new MeshInstance(new Double3(-2, 1, 10), Scale: 0.5));
            Assert.Equal((255, 255, 255), Pixel(two, 32, 64));
            Assert.Equal((255, 255, 255), Pixel(two, 96, 80));
            Assert.Equal(black, Pixel(two, 64, 64));
            Assert.Equal(black, Pixel(two, 32, 90));
            Assert.Equal((255, 255, 255), Pixel(two, 18, 64));
            Assert.Equal(black, Pixel(two, 108, 80));

            // The back is not drawn; a small turn narrows the quad.
            Assert.Equal(black, Middle(quad, tinted, ahead with { Yaw = Math.PI }));
            byte[] turned = Picture(camera, Clear, quad, tinted, ahead with { Yaw = Math.PI / 3 });
            Assert.Equal((255, 255, 255), Pixel(turned, 70, 64));
            Assert.Equal(black, Pixel(turned, 76, 64));

            // uv of the vertices; layer, second and blend are 0.
            tinted.Set("mode", 1);
            byte[] uv = Picture(camera, Clear, quad, tinted, ahead);
            var (u, v, w) = Pixel(uv, 56, 72);
            Assert.True(u is > 58 and < 72 && v is > 185 and < 200 && w == 0, $"uv: {u} {v} {w}");

            // The materials of the engine: layer 0.
            Assert.True(Middle(quad, textured, ahead).Item1 > 150, "textured");
            Assert.True(Middle(quad, triplanar, ahead).Item1 > 150, "triplanar");

            // Two parts of one mesh with two materials: the left square by its vertex colour, the right one by a texture.
            byte[] pair = new byte[8 * StaticMesh.VertexStride];
            Quad(0xFF00FF00).CopyTo(pair, 0);
            Quad(Opaque).CopyTo(pair, 4 * StaticMesh.VertexStride);
            for (int i = 0; i < 8; i++)
            {
                Span<byte> x = pair.AsSpan(i * StaticMesh.VertexStride, 4);
                BinaryPrimitives.WriteSingleLittleEndian(x, BinaryPrimitives.ReadSingleLittleEndian(x) + (i < 4 ? 2 : -2));
            }

            using var parts = new StaticMesh(gl, pair, [0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7],
                new Aabb(new Double3(-3, -1, 0), new Double3(3, 1, 0)));
            using SurfaceMaterial plain = SurfaceMaterial.Model(gl, null);
            target.Begin();
            gl.Viewport(0, 0, Size, Size);
            gl.ClearColor(0, 0, 0, 1);
            gl.DepthMask(1);
            gl.Clear(GlConst.ColorBufferBit | GlConst.DepthBufferBit);
            renderer.Begin(camera, Clear);
            renderer.Draw(parts, plain, [ahead], 0, 6);
            renderer.Draw(parts, textured, [ahead], 6, 6);
            byte[] split = new byte[Size * Size * 4];
            fixed (byte* p = split)
            {
                gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
            }

            target.End();
            var (_, green, _) = Pixel(split, 32, 64);
            var (brick, _, _) = Pixel(split, 96, 64);
            Assert.True(green > 150 && Pixel(split, 32, 64).Item1 == 0, $"vertex colour: {Pixel(split, 32, 64)}");
            Assert.True(brick > 150 && Pixel(split, 96, 64).Item2 == 0, $"texture: {Pixel(split, 96, 64)}");

            // Cooked models. Texture alpha 0, 128 and 255 from left to right in three columns of the picture; white, and vertex alpha 255.
            byte[] masked = new byte[3 * 1 * 4];
            for (int i = 0; i < 3; i++)
            {
                masked[i * 4] = masked[i * 4 + 1] = masked[i * 4 + 2] = 255;
                masked[i * 4 + 3] = (byte)(i == 0 ? 0 : i == 1 ? 128 : 255);
            }

            using GlTextureArray steps = GlTextureArray.Create(gl, 3, 1, 1, 1, masked);
            using var half = new StaticMesh(gl, Quad(0x80FFFFFF), QuadIndices, QuadBounds);

            // The quad is 32 pixels wide around 64, u grows to the right of the picture.
            bool[] Drawn(StaticMesh mesh, SurfaceMaterial material)
            {
                byte[] picture = Picture(camera, Clear, mesh, material, ahead);
                return [Pixel(picture, 53, 64) != black, Pixel(picture, 64, 64) != black, Pixel(picture, 75, 64) != black];
            }

            using (SurfaceMaterial opaque = SurfaceMaterial.Model(gl, steps))
            {
                Assert.SequenceEqual([true, true, true], Drawn(quad, opaque));
                Assert.SequenceEqual([true, true, true], Drawn(hole, opaque));
            }

            using (SurfaceMaterial low = SurfaceMaterial.Model(gl, steps, 0.25))
            using (SurfaceMaterial high = SurfaceMaterial.Model(gl, steps, 0.75))
            using (SurfaceMaterial bare = SurfaceMaterial.Model(gl, null, 0.25))
            using (SurfaceMaterial strict = SurfaceMaterial.Model(gl, null, 0.75))
            {
                Assert.SequenceEqual([false, true, true], Drawn(quad, low));
                Assert.SequenceEqual([false, false, true], Drawn(quad, high));
                Assert.SequenceEqual([false, true, true], Drawn(half, low));    // 0.50 and 0.50
                Assert.SequenceEqual([false, false, false], Drawn(half, high)); // at most 0.50
                Assert.SequenceEqual([true, true, true], Drawn(half, bare));
                Assert.SequenceEqual([false, false, false], Drawn(half, strict));
                Assert.SequenceEqual([true, true, true], Drawn(quad, strict));
            }

            foreach (double bad in new[] { -0.1, double.NaN, double.PositiveInfinity })
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => SurfaceMaterial.Model(gl, null, bad));
            }

            // Both sides: a double sided material draws the back, lit as the front. Culling is on again for the next draw.
            using (SurfaceMaterial one = SurfaceMaterial.Model(gl, null))
            using (SurfaceMaterial both = SurfaceMaterial.Model(gl, null, 0, doubleSided: true))
            {
                (int, int, int) front = Middle(quad, one, ahead);
                Assert.True(front.Item1 > 100, $"lit: {front}");
                Assert.Equal(front, Middle(quad, both, ahead));
                Assert.Equal(black, Middle(quad, one, ahead with { Yaw = Math.PI }));
                Assert.Equal(front, Middle(quad, both, ahead with { Yaw = Math.PI }));
                Assert.Equal(black, Middle(quad, one, ahead with { Yaw = Math.PI }));
                both.DoubleSided = false;
                Assert.Equal(black, Middle(quad, both, ahead with { Yaw = Math.PI }));
            }

            // Large uv keep their precision: 200.3 repeats further on the same texels.
            byte[] Shifted(float by)
            {
                byte[] data = Quad(Opaque);
                for (int i = 0; i < 4; i++)
                {
                    for (int at = 16; at <= 20; at += 4)
                    {
                        Span<byte> value = data.AsSpan((i * StaticMesh.VertexStride) + at, 4);
                        BinaryPrimitives.WriteSingleLittleEndian(value, BinaryPrimitives.ReadSingleLittleEndian(value) + by);
                    }
                }

                return data;
            }

            using (var small = new StaticMesh(gl, Shifted(0.3f), QuadIndices, QuadBounds))
            using (var large = new StaticMesh(gl, Shifted(200.3f), QuadIndices, QuadBounds))
            {
                tinted.Set("mode", 3);
                byte[] first = Picture(camera, Clear, small, tinted, ahead);
                byte[] second = Picture(camera, Clear, large, tinted, ahead);
                for (int i = 0; i < first.Length; i++)
                {
                    // 0 and 255 are the same place of a repeat.
                    int apart = Math.Abs(first[i] - second[i]);
                    Assert.True(Math.Min(apart, 255 - apart) <= 1, $"uv at byte {i}: {first[i]} {second[i]}");
                }

                tinted.Set("mode", 0);
            }

            // Light of the instance.
            tinted.Set("mode", 2);
            int lit = Middle(quad, tinted, ahead).Item1;
            int dark = Middle(quad, tinted, ahead with { Light = 0 }).Item1;
            Assert.True(lit > dark + 100, $"light: {lit} {dark}");
            tinted.Set("mode", 0);

            // Fog: by distance with perspective, from the focus with OrthoHeight.
            var near = new RenderEnvironment(0f, 1f, 0f, FogStart: 1, FogEnd: 2, Daylight: 1);
            var looking = camera with { OrthoHeight = 0 };
            Assert.Equal((0, 255, 0), Pixel(Picture(looking, near, quad, tinted, ahead), 66, 66));
            Assert.Equal((255, 255, 255), Pixel(Picture(camera, near, quad, tinted, ahead), 66, 66));
            Assert.Equal((0, 255, 0), Pixel(Picture(camera, near, quad, tinted, new MeshInstance(new Double3(2.5, 0, 10))), 24, 64));

            // Perspective: the nearer instance covers the farther one whatever their order.
            byte[] deep = Picture(looking, Clear, quad, tinted, ahead with { Tint = 0x00FF00 }, new MeshInstance(new Double3(0, 0, 20), Scale: 3, Tint: 0xFF0000));
            Assert.Equal((0, 255, 0), Pixel(deep, 66, 66));

            // Far from the origin and below zero the picture is the same.
            var far = new Double3(-3_000_000, -70, -5_000_000);
            Assert.SequenceEqual(
                Picture(camera, Clear, quad, textured, ahead with { Yaw = 0.3 }),
                Picture(camera with { Eye = far }, Clear, quad, textured, new MeshInstance(ahead.Position + far, 0.3)));

            // After a new context mesh, material and renderer draw the same.
            byte[] before = Picture(camera, Clear, grey, textured, ahead with { Yaw = 0.3 });
            window.Dispose();
            window = Open();
            gl.RestoreResources();
            Assert.SequenceEqual(before, Picture(camera, Clear, grey, textured, ahead with { Yaw = 0.3 }));
            Assert.Equal(0u, gl.GetError());
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>2 by 2 metres in the plane z = 0, seen from -z, with u and v from 0 at the lower left to 1. The colour is 0xAABBGGRR.</summary>
    internal static byte[] Quad(uint colour)
    {
        byte[] data = new byte[4 * StaticMesh.VertexStride];
        void Vertex(int i, float x, float y, float u, float v)
        {
            Span<byte> at = data.AsSpan(i * StaticMesh.VertexStride, StaticMesh.VertexStride);
            BinaryPrimitives.WriteSingleLittleEndian(at, x);
            BinaryPrimitives.WriteSingleLittleEndian(at[4..], y);
            at[14] = unchecked((byte)-127);
            BinaryPrimitives.WriteSingleLittleEndian(at[16..], u);
            BinaryPrimitives.WriteSingleLittleEndian(at[20..], v);
            BinaryPrimitives.WriteUInt32LittleEndian(at[24..], colour);
        }

        Vertex(0, 1, -1, 0, 0);
        Vertex(1, -1, -1, 1, 0);
        Vertex(2, -1, 1, 1, 1);
        Vertex(3, 1, 1, 0, 1);
        return data;
    }
}
