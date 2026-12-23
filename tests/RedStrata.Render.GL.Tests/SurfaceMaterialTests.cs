using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Materials with the GLSL of a game: their checks, errors and pictures on real desktop and ES contexts.</summary>
public sealed unsafe class SurfaceMaterialTests
{
    private const int Size = 128;
    private const int Metres = 16 * SurfaceVertex.UnitsPerMetre;

    private const string Plain = "void surface(in SurfaceIn s, inout SurfaceOut o) { o.emissive = 1.0; }";

    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    [Test]
    public void ArgumentsAreChecked()
    {
        GlApi gl = FakeGl.Create();
        using var atlas = new GlTextureArray(gl, 4, 4, 1, 1);
        Assert.Throws<ArgumentException>(() => new SurfaceMaterial(gl, " ", Plain));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SurfaceMaterial(gl, new string('n', 65), Plain));
        Assert.Throws<ArgumentException>(() => new SurfaceMaterial(gl, "m", ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SurfaceMaterial(gl, "m", new string(' ', SurfaceMaterial.MaxSourceLength) + "x"));
        Assert.Throws<ArgumentException>(() => new SurfaceMaterial(gl, "m", Plain,
            atlas, atlas, atlas, atlas, atlas, atlas, atlas, atlas, atlas));
        Assert.Throws<ArgumentNullException>(() => new SurfaceMaterial(gl, "m", Plain, atlas, null!));
        Assert.Throws<ArgumentNullException>(() => SurfaceMaterial.Textured(gl, null!));

        foreach (double metres in new[] { 0.0, -2, 0.1, 3, 2048, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SurfaceMaterial.Triplanar(gl, atlas, metres));
        }

        foreach (double metres in new[] { 0.125, 0.5, 2, 3.2, 1024 })
        {
            SurfaceMaterial.Triplanar(gl, atlas, metres).Dispose();
        }

        using var material = new SurfaceMaterial(gl, "m", "uniform float wet;\n" + Plain);
        material.Set("wet", 1); // Declared, and this GL reports no uniforms: ignored.
        Assert.Throws<ArgumentException>(() => material.Set("we", 1));
        Assert.Throws<ArgumentException>(() => material.Set("dry", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => material.Set("wet", double.NaN));

        using var voxels = new VoxelRenderer(gl);
        using var foreign = new SurfaceMaterial(FakeGl.Create(), "f", Plain);
        Assert.Throws<ArgumentException>(() => voxels.SurfaceMaterial = foreign);
        voxels.SurfaceMaterial = material;
        voxels.SurfaceMaterial = null;
        material.Dispose();
        material.Dispose();
        Assert.Throws<ObjectDisposedException>(() => voxels.SurfaceMaterial = material);
        Assert.Throws<ObjectDisposedException>(() => material.Set("wet", 1));

        // A disposed texture would give a black picture, so drawing throws.
        using var textured = SurfaceMaterial.Textured(gl, atlas);
        voxels.SurfaceMaterial = textured;
        voxels.SetSection(0, 0, 0, default, 0, default, 0, new byte[4 * SurfaceVertex.Bytes], 4);
        var down = new Camera(new Double3(8, 50, 8), 0, -Math.PI / 2, 1.2, Size, Size);
        voxels.Render(down, Clear);
        atlas.Dispose();
        Assert.Throws<ObjectDisposedException>(() => voxels.Render(down, Clear));
    }

    [Test]
    public void ErrorsPointToTheLineOfTheGame()
    {
        // The formats of NVIDIA, of Adreno, Mali and ANGLE, and of Mesa. 20 lines stand before the text of the game.
        foreach (string log in new[]
        {
            "0(23) : error C1008: undefined variable \"x\"",
            "ERROR: 0:23: 'x' : undeclared identifier",
            "0:23(5): error: `x' undeclared",
        })
        {
            string message = SurfaceMaterial.Describe("water", new ShaderBuildException(log, linking: false), 20, 4);
            Assert.True(message.StartsWith("Surface material 'water' does not compile at line 3 of its surface source", StringComparison.Ordinal), message);
            Assert.True(message.Contains("line 3", StringComparison.Ordinal) && !message.Contains("23", StringComparison.Ordinal), message);
        }

        string missing = SurfaceMaterial.Describe("water", new ShaderBuildException("0(90) : error C3001: no definition", linking: true), 20, 4);
        Assert.True(missing.Contains("does not link", StringComparison.Ordinal) && missing.Contains("must define void surface", StringComparison.Ordinal), missing);
        Assert.True(missing.Contains("outside the surface source", StringComparison.Ordinal), missing);
    }

    [Test(Category = "gl")]
    public void DesktopRunsGameMaterials() => Runs(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void EsRunsGameMaterials() => Runs(GraphicsProfile.Es30);

    private static void Runs(GraphicsProfile profile)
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

            // Two textures of the game: red and green halves of a metre, and plain grey.
            byte[] texels = new byte[2 * 8 * 8 * 4];
            for (int i = 0; i < 8 * 8; i++)
            {
                texels[i * 4 + (i % 8 < 4 ? 0 : 1)] = 255;
                texels.AsSpan((8 * 8 + i) * 4, 3).Fill(128);
            }

            for (int i = 3; i < texels.Length; i += 4)
            {
                texels[i] = 255;
            }

            using GlTextureArray first = GlTextureArray.Create(gl, 8, 8, 2, 1, texels);
            using GlTextureArray second = GlTextureArray.Create(gl, 8, 8, 2, 1, texels);

            BrokenTextFailsAtCreation(gl);

            const string Source = """
                // Комментарий: any text is allowed in comments.
                uniform float level;
                uniform vec2 pair;
                uniform vec3 paint;
                uniform vec4 quad;
                uniform int mode;
                uniform bool swapped;
                uniform float unused;
                void surface(in SurfaceIn s, inout SurfaceOut o) {
                    o.emissive = 1.0;
                    if (mode == 0) o.color = paint * level + vec3(pair, quad.w);
                    else if (mode == 1) {
                        vec3 a = textureGrad(uTex0, vec3(s.uv, 0.0), s.uvDx, s.uvDy).rgb;
                        vec3 b = textureGrad(uTex1, vec3(s.uv, 1.0), s.uvDx, s.uvDy).rgb;
                        o.color = swapped ? b : a;
                    } else if (mode == 2) {
                        o.color = vec3(1.0, 0.0, 0.0);
                        o.alpha = fract(s.local.x) < 0.5 ? 0.0 : 1.0;
                    } else {
                        o.color = vec3(1.0, 0.0, 0.0);
                        o.emissive = level;
                        if (quad.x > 0.5) o.normal = vec3(1.0, 0.0, 0.0);
                    }
                }
                """;
            using var game = new SurfaceMaterial(gl, "game", Source, first, second);
            voxels.SurfaceMaterial = game;
            game.Set("unused", 4);
            Assert.Throws<ArgumentException>(() => game.Set("levels", 1));

            var camera = Over(0);
            void Upload(int cx, byte light = 0)
            {
                SurfaceVertex[] floor = Floor(light);
                voxels.SetSection(cx, 0, 0, default, 0, default, 0, MemoryMarshal.AsBytes(floor.AsSpan()), floor.Length);
            }

            byte[] Picture(in Camera cam)
            {
                voxels.Render(cam, Clear);
                byte[] pixels = new byte[Size * Size * 4];
                fixed (byte* p = pixels)
                {
                    gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
                }

                Assert.Equal(0u, gl.GetError());
                return pixels;
            }

            (int, int, int) Pixel(byte[] picture, int x, int y) => (picture[(y * Size + x) * 4], picture[(y * Size + x) * 4 + 1], picture[(y * Size + x) * 4 + 2]);

            (int, int, int) Middle() => Pixel(Picture(camera), 66, 66);

            // Every kind of uniform arrives.
            Upload(0);
            game.Set("level", 0.2);
            game.Set("paint", 1, 0, 0);
            game.Set("pair", 0, 0.4);
            game.Set("quad", 0, 0, 0, 0.6);
            Assert.Equal((51, 102, 153), Middle());

            // Own textures: a metre is 8 pixels, red then green towards +x, which is to the left here.
            game.Set("mode", 1);
            byte[] striped = Picture(camera);
            Assert.Equal((0, 255, 0), Pixel(striped, 65, 66));
            Assert.Equal((255, 0, 0), Pixel(striped, 70, 66));
            game.Set("swapped", 1);
            Assert.Equal((128, 128, 128), Middle());

            // A cut-out: the sky shows through the first half of every metre.
            game.Set("mode", 2);
            byte[] holes = Picture(camera);
            Assert.Equal((255, 0, 0), Pixel(holes, 65, 66));
            Assert.Equal((0, 0, 102), Pixel(holes, 70, 66));

            // Emissive and a normal of the game, on a surface in full sky light.
            Upload(0, light: 0x0F);
            game.Set("mode", 3);
            game.Set("level", 0);
            game.Set("quad", 0, 0, 0, 0);
            Assert.Equal((255, 0, 0), Middle());
            game.Set("quad", 1, 0, 0, 0);
            Assert.Equal((204, 0, 0), Middle()); // the face shade of the east side
            Upload(0);
            game.Set("level", 0.5);
            int half = Pixel(Picture(camera), 66, 66).Item1;
            Assert.True(half is > 125 and < 140, $"half emissive: {half}");

            // After a new context the material draws the same, with the values it was given.
            game.Set("mode", 1);
            game.Set("swapped", 0);
            byte[] before = Picture(camera);
            window.Dispose();
            window = Open();
            gl.RestoreResources();
            Upload(0);
            Assert.SequenceEqual(before, Picture(camera));
            voxels.Clear();

            NoSeamAtTheWrap(gl, voxels, first, Picture);
            voxels.SurfaceMaterial = null;
            Assert.Equal(0u, gl.GetError());
        }
        finally
        {
            window.Dispose();
        }
    }

    private delegate byte[] PictureOf(in Camera camera);

    /// <summary>
    /// Two sections side by side, seen across their border: near the origin, across the 1024 m wrap on both sides of zero and far away.
    /// What repeats in 1024 m looks the same everywhere.
    /// </summary>
    private static void NoSeamAtTheWrap(GlApi gl, VoxelRenderer voxels, GlTextureArray atlas, PictureOf picture)
    {
        const string World = """
            void surface(in SurfaceIn s, inout SurfaceOut o) {
                o.color = vec3(fract(s.position.x / 8.0), fract(s.position.z / 4.0), 0.0);
                o.emissive = 1.0;
            }
            """;
        using var world = new SurfaceMaterial(gl, "world", World);
        using SurfaceMaterial triplanar = SurfaceMaterial.Triplanar(gl, atlas, 2);
        foreach (SurfaceMaterial material in new[] { world, triplanar })
        {
            voxels.SurfaceMaterial = material;
            byte[]? reference = null;
            foreach (int cx in new[] { 10, 63, -1, 64 * 10_000 + 63 })
            {
                voxels.Clear();
                SurfaceVertex[] floor = Floor(0);
                voxels.SetSection(cx, 0, 0, default, 0, default, 0, MemoryMarshal.AsBytes(floor.AsSpan()), floor.Length);
                voxels.SetSection(cx + 1, 0, 0, default, 0, default, 0, MemoryMarshal.AsBytes(floor.AsSpan()), floor.Length);
                byte[] seen = picture(Over(cx * 16 + 8));
                if (reference == null)
                {
                    reference = seen;
                    int colours = 0;
                    for (int i = 4; i < seen.Length; i += 4)
                    {
                        colours += seen[i] != seen[i - 4] || seen[i + 1] != seen[i - 3] ? 1 : 0;
                    }

                    Assert.True(colours > Size, $"{material.Name}: the picture is flat");
                    continue;
                }

                int wrong = 0;
                for (int i = 0; i < seen.Length; i++)
                {
                    wrong += Math.Abs(seen[i] - reference[i]) > 2 ? 1 : 0;
                }

                Assert.True(wrong < Size, $"{material.Name} at section {cx}: {wrong} bytes differ");
            }
        }

        voxels.Clear();
    }

    private static void BrokenTextFailsAtCreation(GlApi gl)
    {
        string Fails(string source)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => new SurfaceMaterial(gl, "water", source));
            Assert.True(e.Message.Contains("'water'", StringComparison.Ordinal), e.Message);
            Assert.Equal(0u, gl.GetError());
            return e.Message;
        }

        string typo = Fails("void surface(in SurfaceIn s, inout SurfaceOut o)\r\n{\r\n    o.color = nothing;\r\n}\r\n");
        Assert.True(typo.Contains("at line 3 of its surface source", StringComparison.Ordinal), typo);
        string first = Fails("float x = oops;\n" + Plain);
        Assert.True(first.Contains("at line 1 of its surface source", StringComparison.Ordinal), first);

        Fails("float f() { return 1.0; }");
        Fails("void surface(in SurfaceIn s, out SurfaceOut o) { o.color = vec3(1.0); }");
        Fails("uniform sampler2D own;\nvoid surface(in SurfaceIn s, inout SurfaceOut o) { o.color = texture(own, s.uv).rgb; }");
        Fails("uniform mat3 m;\nvoid surface(in SurfaceIn s, inout SurfaceOut o) { o.color = m * s.tint; }");
        Fails("uniform vec3 many[4];\nvoid surface(in SurfaceIn s, inout SurfaceOut o) { o.color = many[int(s.layer) & 3]; }");
        Fails("void surface(in SurfaceIn s, inout SurfaceOut o) { o.color = texture(uTex0, vec3(s.uv, 0.0)).rgb; }");
    }

    /// <summary>Straight down, 16 by 16 metres around x = the given metre + 8, z = 8.</summary>
    private static Camera Over(double x) => new(new Double3(x + 8, 50, 8), 0, -Math.PI / 2, 1.2, Size, Size)
    {
        OrthoHeight = 16,
        FocusDistance = 50,
    };

    /// <summary>A quad facing up that covers the section, counter-clockwise from above.</summary>
    private static SurfaceVertex[] Floor(byte light)
    {
        SurfaceVertex Corner(int x, int z) => new(x, 0, z, 0, 127, 0, 0, light);

        return [Corner(0, 0), Corner(0, Metres), Corner(Metres, Metres), Corner(Metres, 0)];
    }
}
