using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Which programs are built and when, and what is left after a program that does not compile. No graphics card.</summary>
public sealed unsafe class ProgramTests
{
    private static readonly RenderEnvironment Clear = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);
    private static readonly List<string> Sources = new();
    private static int s_compiles, s_generated, s_checks;

    [UnmanagedCallersOnly]
    private static nint Nothing() => 0;

    [UnmanagedCallersOnly]
    private static void CompileStatus(uint shader, uint name, int* value)
    {
        s_checks++;
        *value = s_compiles-- > 0 ? 1 : 0;
    }

    [UnmanagedCallersOnly]
    private static void LinkStatus(uint program, uint name, int* value) => *value = 1;

    [UnmanagedCallersOnly]
    private static void Generate(int count, uint* names) => *names = (uint)++s_generated;

    [UnmanagedCallersOnly]
    private static void Source(uint shader, int count, byte** text, int* length) => Sources.Add(Encoding.UTF8.GetString(*text, *length));

    private static GlApi Fake(int compiles = int.MaxValue)
    {
        Sources.Clear();
        (s_compiles, s_generated, s_checks) = (compiles, 0, 0);
        return new GlApi(static name => name switch
        {
            "glGetShaderiv" => (nint)(delegate* unmanaged<uint, uint, int*, void>)&CompileStatus,
            "glGetProgramiv" => (nint)(delegate* unmanaged<uint, uint, int*, void>)&LinkStatus,
            "glGenBuffers" or "glGenVertexArrays" or "glGenTextures" => (nint)(delegate* unmanaged<int, uint*, void>)&Generate,
            "glShaderSource" => (nint)(delegate* unmanaged<uint, int, byte**, int*, void>)&Source,
            _ => (nint)(delegate* unmanaged<nint>)&Nothing,
        });
    }

    private static int Discarding() => Sources.Count(s => s.Contains("#define RS_ALPHA_TEST", StringComparison.Ordinal));

    [Test]
    public void AFailedConstructorLeavesNothingToRestore()
    {
        (int Compiles, Action<GlApi> Create)[] renderers =
        [
            (4, static gl => new VoxelRenderer(gl).Dispose()), // the third program
            (2, static gl => new SkyRenderer(gl).Dispose()), // the second one
            (0, static gl => new HudRenderer(gl).Dispose()),
        ];

        foreach ((int compiles, Action<GlApi> create) in renderers)
        {
            GlApi gl = Fake(compiles);
            Assert.Throws<InvalidOperationException>(() => create(gl));
            (s_compiles, s_generated, s_checks) = (int.MaxValue, 0, 0);
            gl.RestoreResources();
            Assert.Equal((0, 0), (s_checks, s_generated));
        }
    }

    [Test]
    public void TheDefaultMaterialWaitsForASurface()
    {
        GlApi gl = Fake();
        using var voxels = new VoxelRenderer(gl);
        int own = Sources.Count;
        byte[] cubes = new byte[4 * 8];
        voxels.SetSection(0, 0, 0, cubes, 4, default, 0);
        gl.RestoreResources();
        Assert.Equal(own * 2, Sources.Count);

        Sources.Clear();
        voxels.SetSection(0, 0, 0, cubes, 4, default, 0, new byte[4 * SurfaceVertex.Bytes], 4);
        Assert.Equal((2, 0), (Sources.Count, Discarding()));
    }

    [Test]
    public void OnlyMaterialsThatDropPixelsDiscard()
    {
        const string Plain = "void surface(in SurfaceIn s, inout SurfaceOut o) { o.emissive = 1.0; }";
        GlApi gl = Fake();
        using var atlas = new GlTextureArray(gl, 4, 4, 1, 1);
        using SurfaceMaterial textured = SurfaceMaterial.Textured(gl, atlas);
        using SurfaceMaterial triplanar = SurfaceMaterial.Triplanar(gl, atlas, 2);
        Assert.Equal(4, Sources.Count); // land only, until a mesh is drawn
        using SurfaceMaterial solid = new(gl, "solid", Plain, opaque: true, atlas);
        using SurfaceMaterial model = SurfaceMaterial.Model(gl, null);
        Assert.Equal(0, Discarding());
        Assert.Throws<ArgumentException>(() => model.Set("cutoff", 0.5));
        model.Set("cutoff", 0);

        using SurfaceMaterial own = new(gl, "own", Plain);
        Assert.Equal(2, Discarding()); // the fragment shaders of land and meshes
        using SurfaceMaterial cutout = SurfaceMaterial.Model(gl, atlas, 0.5);
        Assert.Equal(3, Discarding());
        cutout.Set("cutoff", 0.25);
    }

    [Test]
    public void AMeshRendererPreparesAMaterialOnce()
    {
        GlApi gl = Fake();
        using var atlas = new GlTextureArray(gl, 4, 4, 1, 1);
        using SurfaceMaterial textured = SurfaceMaterial.Textured(gl, atlas);
        using var meshes = new MeshRenderer(gl);
        Sources.Clear();
        meshes.Prepare(textured);
        meshes.Prepare(textured);
        Assert.Equal(2, Sources.Count);

        using var other = new MeshRenderer(Fake());
        Assert.Throws<ArgumentException>(() => other.Prepare(textured));
    }

    [Test]
    public void BadPositionsAndLinesAreRefused()
    {
        GlApi gl = Fake();
        using var material = new SurfaceMaterial(gl, "spot", "uniform vec3 spot; void surface(in SurfaceIn s, inout SurfaceOut o) {}");
        material.SetPosition("spot", new Double3(-1e12, 0, 5));
        Assert.Throws<ArgumentException>(() => material.SetPosition("none", default));
        Assert.Throws<ArgumentOutOfRangeException>(() => material.SetPosition("spot", new Double3(double.PositiveInfinity, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => material.SetPosition("spot", new Double3(0, double.NaN, 0)));

        var cam = new Camera(default, 0, 0, 1.2, 100, 100);
        using var lines = new LineRenderer(gl);
        lines.Draw(cam, default, 0);
        lines.Draw(cam, new Double3[LineRenderer.MaxSegments * 2], 0);
        lines.Draw(cam with { Width = 0 }, new Double3[2], 0);
        Assert.Throws<ArgumentException>(() => lines.Draw(cam, new Double3[3], 0));
        Assert.Throws<ArgumentException>(() => lines.Draw(cam, new Double3[(LineRenderer.MaxSegments * 2) + 2], 0));
        Assert.Throws<ArgumentException>(() => lines.Draw(cam, [default, new Double3(0, double.NaN, 0)], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => lines.Draw(cam, new Double3[2], 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => lines.Draw(cam, new Double3[2], 0, double.NaN));
        lines.Dispose();
        Assert.Throws<ObjectDisposedException>(() => lines.Draw(cam, new Double3[2], 0));
    }

    [Test]
    public void AMeshOfADisposedRendererTakesNoData()
    {
        GlApi gl = Fake();
        var renderer = new SurfaceRenderer(gl);
        GpuSurfaceMesh mesh = renderer.CreateMesh();
        renderer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => mesh.SetData(default, 1, new byte[4 * SurfaceVertex.Bytes]));
    }

    [Test]
    public void AParallelViewWithAnEmptyViewportDrawsNothingAndDoesNotThrow()
    {
        GlApi gl = Fake();
        using var voxels = new VoxelRenderer(gl);
        voxels.SetSection(0, 0, 0, default, 0, new byte[4 * 8], 4);
        voxels.Render(new Camera(new Double3(8, 8, -20), 0, 0, 1.2, 0, 0) { OrthoHeight = 10 }, Clear);
    }
}
