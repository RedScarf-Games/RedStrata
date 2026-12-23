using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.App;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed unsafe class GpuModelTests
{
    private const uint Red = 0xFF0000FF, Green = 0xFF00FF00, White = 0xFFFFFFFF;
    private const int Size = 64;
    private static readonly RenderEnvironment Day = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);
    private static readonly Camera Front = new(default, 0, 0, 1.2, Size, Size) { OrthoHeight = 2, FocusDistance = 10 };

    private readonly record struct Part(string Name, uint Color, bool Textured = false, float Cutoff = 0, bool DoubleSided = false);

    // Wall and door have the same settings; roof and leaves differ from them and from each other.
    private static readonly Part[] House =
    [
        new("wall", Red, Textured: true),
        new("roof", Green),
        new("door", White, Textured: true),
        new("leaves", White, Textured: true, Cutoff: 0.5f, DoubleSided: true),
    ];

    [Test]
    public void SubmeshesWithEqualSettingsShareAMaterial()
    {
        GlApi gl = CountingGl.Create();
        using var model = new GpuModel(gl, Asset(House));

        Assert.Equal(4, model.SubmeshCount);
        Assert.True(ReferenceEquals(model.Material(0), model.Material(2)));
        Assert.False(ReferenceEquals(model.Material(0), model.Material(1)));
        Assert.False(ReferenceEquals(model.Material(0), model.Material(3)));
        Assert.True(ReferenceEquals(model.Material("leaves"), model.Material(3)));
        Assert.True(model.Material("leaves").DoubleSided);
        Assert.NotNull(model.Texture);
        Assert.Equal(3, CountingGl.Programs.Count);
        Assert.Throws<ArgumentException>(() => model.Material("chimney"));
        Assert.Throws<ArgumentException>(() => model.Material("Wall"));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.Material(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.Material(4));
    }

    [Test]
    public void DrawsEverySubmeshAndCountsTheInstancesInView()
    {
        GlApi gl = CountingGl.Create();
        using var renderer = new MeshRenderer(gl);
        using var model = new GpuModel(gl, Asset(House), renderer);
        MeshInstance[] instances = [new(new Double3(0, 0, 10)), new(new Double3(1000, 0, 10))];
        renderer.Begin(Front, Day);

        Assert.Equal(1, model.Draw(renderer, instances));
        Assert.SequenceEqual([(6, 1), (6, 1), (6, 1), (6, 1)], CountingGl.Draws);

        CountingGl.Draws.Clear();
        using var own = SurfaceMaterial.Model(gl, null);
        Assert.Equal(1, model.Draw(renderer, own, instances));
        Assert.SequenceEqual([(24, 1)], CountingGl.Draws);

        Assert.Equal(0, model.Draw(renderer, []));
    }

    [Test]
    public void DisposeFreesEverythingAndLeavesTheGameMaterialAlone()
    {
        GlApi gl = CountingGl.Create();
        using var renderer = new MeshRenderer(gl);
        using var own = SurfaceMaterial.Model(gl, null);
        int before = CountingGl.Live;
        var model = new GpuModel(gl, Asset(House));
        model.Dispose();
        model.Dispose();

        Assert.Equal(before, CountingGl.Live);
        renderer.Begin(Front, Day);
        Assert.Throws<ObjectDisposedException>(() => model.Draw(renderer, []));
        Assert.Throws<ObjectDisposedException>(() => model.Draw(renderer, own, []));
        Assert.Throws<ObjectDisposedException>(() => model.Material(0));
    }

    [Test]
    public void AFailedConstructorFreesWhatItMade()
    {
        MeshAsset asset = Asset(House);

        // Every material is one program of two shaders: each of them fails once.
        for (int shader = 1; shader <= 6; shader++)
        {
            GlApi gl = CountingGl.Create();
            CountingGl.FailShader = shader;
            Assert.Throws<InvalidOperationException>(() => new GpuModel(gl, asset));
            Assert.Equal(0, CountingGl.Live);
            gl.RestoreResources(); // Nothing of the model is left to rebuild.
            Assert.Equal(0, CountingGl.Live);
        }

        GlApi other = CountingGl.Create();
        using var renderer = new MeshRenderer(new GlApi(CountingGl.Loader));
        int before = CountingGl.Live;
        Assert.Throws<ArgumentException>(() => new GpuModel(other, asset, renderer));
        Assert.Equal(before, CountingGl.Live);
    }

    [Test]
    public void ARestoredContextRebuildsTheModel()
    {
        GlApi gl = CountingGl.Create();
        using var renderer = new MeshRenderer(gl);
        using var model = new GpuModel(gl, Asset(House));
        int made = CountingGl.Live;

        gl.RestoreResources();

        Assert.Equal(2 * made, CountingGl.Live); // The old names were lost with the context, not deleted.
        renderer.Begin(Front, Day);
        Assert.Equal(1, model.Draw(renderer, [new(new Double3(0, 0, 10))]));
    }

    [Test(Category = "gl")]
    public void ItsPictureAndAGameMaterial()
    {
        using var window = Win32GameWindow.Create(new GameWindowOptions { Width = Size, Height = Size, Hidden = true, VSync = false });
        var gl = new GlApi(window.GetProcAddress);
        var clear = (delegate* unmanaged<uint, void>)window.GetProcAddress("glClear");
        using var renderer = new MeshRenderer(gl);
        using var model = new GpuModel(gl, Asset([new("wall", Red, Textured: true), new("roof", Green)]), renderer);
        const string Ghost = """
            void surface(in SurfaceIn s, inout SurfaceOut o) {
                o.emissive = 1.0;
                o.color = vec3(0.0, 0.0, 1.0);
            }
            """;
        using var ghost = new SurfaceMaterial(gl, "ghost", Ghost, opaque: true);
        MeshInstance[] here = [new(new Double3(0, 0, 10))];

        // The first quad is at +X, which is the left of the screen.
        Assert.Equal(("red", "green"), Picture(null));
        Assert.Equal(("blue", "blue"), Picture(ghost));
        gl.RestoreResources();
        Assert.Equal(("red", "green"), Picture(null));

        (string, string) Picture(SurfaceMaterial? own)
        {
            clear(GlConst.ColorBufferBit | GlConst.DepthBufferBit);
            renderer.Begin(Front, Day);
            Assert.Equal(1, own is null ? model.Draw(renderer, here) : model.Draw(renderer, own, here));
            byte[] pixels = Screenshot.ReadRgba(window);
            return (Colour(pixels, Size / 4), Colour(pixels, 3 * Size / 4));
        }

        static string Colour(byte[] pixels, int x)
        {
            int at = ((Size / 2 * Size) + x) * 4;
            (byte r, byte g, byte b) = (pixels[at], pixels[at + 1], pixels[at + 2]);
            return r > g + 40 && r > b + 40 ? "red" : g > r + 40 && g > b + 40 ? "green" : b > r + 40 && b > g + 40 ? "blue" : $"{r} {g} {b}";
        }
    }

    /// <summary>
    /// A cooked model of unit quads towards -Z, one submesh each: the first at x 0 to 1, the next at -1 to 0, and so on in turn. The texture is
    /// one white texel.
    /// </summary>
    private static MeshAsset Asset(Part[] parts)
    {
        bool textured = Array.Exists(parts, p => p.Textured);
        using var w = new ByteWriter();
        w.WriteU32(MeshLoader.FormatVersion);
        w.WriteU32((uint)(4 * parts.Length));
        w.WriteU32((uint)(6 * parts.Length));
        w.WriteU32((uint)parts.Length);
        w.WriteU32(textured ? 20u : 0u);
        w.WriteU32(0); // No solids.
        foreach (float bound in (ReadOnlySpan<float>)[-1, -1, 0, 1, 1, 0])
        {
            w.WriteF32(bound);
        }

        for (int i = 0; i < parts.Length; i++)
        {
            w.WriteU32((uint)(6 * i));
            w.WriteU32(6);
            w.WriteU8((byte)((parts[i].Textured ? 1 : 0) | (parts[i].DoubleSided ? 2 : 0)));
            w.WriteF32(parts[i].Cutoff);
            w.WriteString(parts[i].Name);
        }

        for (int i = 0; i < parts.Length; i++)
        {
            float low = i % 2 == 0 ? 0 : -1, high = low + 1;
            Vertex(high, -1, parts[i].Color);
            Vertex(low, -1, parts[i].Color);
            Vertex(low, 1, parts[i].Color);
            Vertex(high, 1, parts[i].Color);
        }

        for (uint i = 0; i < parts.Length; i++)
        {
            foreach (uint corner in (ReadOnlySpan<uint>)[0, 1, 2, 0, 2, 3])
            {
                w.WriteU32((4 * i) + corner);
            }
        }

        if (textured)
        {
            w.WriteU32(1);
            w.WriteU32(1);
            w.WriteU16(1); // One layer of RGBA8 with one mip, sRGB.
            w.WriteU8(TextureLoader.FormatRgba8);
            w.WriteU8(1);
            w.WriteU32(1);
            w.WriteU32(White);
        }

        return new MeshLoader().Parse(w.WrittenSpan, null!);

        void Vertex(float x, float y, uint color)
        {
            w.WriteF32(x);
            w.WriteF32(y);
            w.WriteF32(0);
            w.WriteU32(0x00810000); // Normal (0, 0, -127).
            w.WriteF32(0.5f);
            w.WriteF32(0.5f);
            w.WriteU32(color);
        }
    }

    /// <summary>An OpenGL that draws nothing and keeps the names of the objects that are not deleted.</summary>
    private static class CountingGl
    {
        private static readonly HashSet<uint> Buffers = new(), Textures = new(), Arrays = new(), Shaders = new();
        private static uint s_last;
        private static int s_shader;

        public static HashSet<uint> Programs { get; } = new();

        /// <summary>Instanced draws: indices and instances.</summary>
        public static List<(int Indices, int Instances)> Draws { get; } = new();

        /// <summary>The shader, counted from 1, that does not compile; 0 is none.</summary>
        public static int FailShader { get; set; }

        public static int Live => Buffers.Count + Textures.Count + Arrays.Count + Shaders.Count + Programs.Count;

        public static GlApi Create()
        {
            foreach (HashSet<uint> set in (ReadOnlySpan<HashSet<uint>>)[Buffers, Textures, Arrays, Shaders, Programs])
            {
                set.Clear();
            }

            Draws.Clear();
            FailShader = 0;
            s_shader = 0;
            return new GlApi(Loader);
        }

        public static nint Loader(string function) => function switch
        {
            "glGenBuffers" => (nint)(delegate* unmanaged<int, uint*, void>)&GenBuffers,
            "glDeleteBuffers" => (nint)(delegate* unmanaged<int, uint*, void>)&DeleteBuffers,
            "glGenTextures" => (nint)(delegate* unmanaged<int, uint*, void>)&GenTextures,
            "glDeleteTextures" => (nint)(delegate* unmanaged<int, uint*, void>)&DeleteTextures,
            "glGenVertexArrays" => (nint)(delegate* unmanaged<int, uint*, void>)&GenArrays,
            "glDeleteVertexArrays" => (nint)(delegate* unmanaged<int, uint*, void>)&DeleteArrays,
            "glCreateShader" => (nint)(delegate* unmanaged<uint, uint>)&CreateShader,
            "glDeleteShader" => (nint)(delegate* unmanaged<uint, void>)&DeleteShader,
            "glCreateProgram" => (nint)(delegate* unmanaged<uint>)&CreateProgram,
            "glDeleteProgram" => (nint)(delegate* unmanaged<uint, void>)&DeleteProgram,
            "glGetShaderiv" => (nint)(delegate* unmanaged<uint, uint, int*, void>)&GetShader,
            "glGetProgramiv" => (nint)(delegate* unmanaged<uint, uint, int*, void>)&GetProgram,
            "glDrawElementsInstanced" => (nint)(delegate* unmanaged<uint, int, uint, void*, int, void>)&DrawElements,

            // The caller cleans up the arguments on every 64-bit platform, so one function can stand for all others.
            _ => (nint)(delegate* unmanaged<nint>)&Nothing,
        };

        private static void Generate(HashSet<uint> set, int count, uint* names)
        {
            for (int i = 0; i < count; i++)
            {
                set.Add(names[i] = ++s_last);
            }
        }

        private static void Delete(HashSet<uint> set, int count, uint* names)
        {
            for (int i = 0; i < count; i++)
            {
                set.Remove(names[i]);
            }
        }

        [UnmanagedCallersOnly]
        private static nint Nothing() => 0;

        [UnmanagedCallersOnly]
        private static void GenBuffers(int count, uint* names) => Generate(Buffers, count, names);

        [UnmanagedCallersOnly]
        private static void DeleteBuffers(int count, uint* names) => Delete(Buffers, count, names);

        [UnmanagedCallersOnly]
        private static void GenTextures(int count, uint* names) => Generate(Textures, count, names);

        [UnmanagedCallersOnly]
        private static void DeleteTextures(int count, uint* names) => Delete(Textures, count, names);

        [UnmanagedCallersOnly]
        private static void GenArrays(int count, uint* names) => Generate(Arrays, count, names);

        [UnmanagedCallersOnly]
        private static void DeleteArrays(int count, uint* names) => Delete(Arrays, count, names);

        [UnmanagedCallersOnly]
        private static uint CreateShader(uint type)
        {
            Shaders.Add(++s_last);
            return s_last;
        }

        [UnmanagedCallersOnly]
        private static void DeleteShader(uint name) => Shaders.Remove(name);

        [UnmanagedCallersOnly]
        private static uint CreateProgram()
        {
            Programs.Add(++s_last);
            return s_last;
        }

        [UnmanagedCallersOnly]
        private static void DeleteProgram(uint name) => Programs.Remove(name);

        [UnmanagedCallersOnly]
        private static void GetShader(uint shader, uint name, int* value) => *value = ++s_shader == FailShader ? 0 : 1;

        [UnmanagedCallersOnly]
        private static void GetProgram(uint program, uint name, int* value) => *value = 1;

        [UnmanagedCallersOnly]
        private static void DrawElements(uint mode, int count, uint type, void* offset, int instances) => Draws.Add((count, instances));
    }
}
