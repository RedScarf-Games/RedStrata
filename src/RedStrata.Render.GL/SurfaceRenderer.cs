using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>
/// Draws <see cref="GpuSurfaceMesh"/> objects with a <see cref="SurfaceMaterial"/>, with the light and the fog of the land. Owns the index buffer
/// that its meshes share; not thread-safe.
/// </summary>
/// <remarks>
/// Each frame: <see cref="Begin"/>, then <see cref="Draw"/> once per material. Meshes outside the view are dropped one by one; drawing does not
/// allocate. Dispose the meshes before the renderer. Draw opaque materials first and those of <see cref="SurfaceMaterial.Transparent"/> last.
/// </remarks>
public sealed unsafe class SurfaceRenderer : IDisposable
{
    private const double WorldPeriod = 1024;

    private readonly GlApi _gl;
    private readonly float[] _tint = new float[VoxelShaders.TintCount * 3];
    // Of transparent draws only: the depth of the meshes in view and their places in the list. They grow with the longest list.
    private float[] _depths = [];
    private int[] _order = [];
    private Camera _camera;
    private RenderEnvironment _env;
    private Mat4 _view;
    private Mat4 _proj;
    private Frustum _frustum;
    private bool _begun;
    private bool _disposed;

    internal QuadIndexBuffer Indices { get; }

    internal bool IsDisposed => _disposed;

    /// <summary>Requires a current GL context.</summary>
    public SurfaceRenderer(GlApi gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        Indices = new QuadIndexBuffer(gl);
        _tint.AsSpan().Fill(1f);
    }

    /// <summary>A new, empty mesh of this renderer.</summary>
    public GpuSurfaceMesh CreateMesh()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new GpuSurfaceMesh(this, _gl);
    }

    /// <summary>
    /// Compiles what this renderer needs of the material now, not at its first draw: for a loading screen or a check of all materials.
    /// </summary>
    /// <exception cref="InvalidOperationException">The material does not compile or link.</exception>
    public void Prepare(SurfaceMaterial material)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(material);
        material.PrepareScaled();
    }

    /// <summary>As <see cref="VoxelRenderer.SetTintPalette"/>: 16 colours as 48 floats; entry 0 stays white. All are white at first.</summary>
    public void SetTintPalette(ReadOnlySpan<float> rgb16)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (rgb16.Length < _tint.Length)
        {
            throw new ArgumentException("Tint palette needs 48 floats.", nameof(rgb16));
        }

        rgb16[.._tint.Length].CopyTo(_tint);
        _tint.AsSpan(0, 3).Fill(1f);
    }

    /// <summary>Sets the viewer and the light for the following draws.</summary>
    public void Begin(in Camera cam, in RenderEnvironment env)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _view = CameraMatrices.View(cam);
        _proj = CameraMatrices.Projection(cam);
        _frustum = Frustum.FromViewProjection(Mat4.Multiply(_proj, _view));
        _camera = cam;
        _env = env;
        _begun = true;
    }

    /// <summary>
    /// Draws the meshes that are in view into the bound framebuffer. If any is, sets the viewport, depth test and depth writes, back face
    /// culling and no blending. A transparent material draws the meshes from the farthest centre to the nearest with blending and without depth
    /// writes; depth writes are on and blending is off again afterwards.
    /// </summary>
    /// <returns>Number of meshes drawn.</returns>
    /// <exception cref="ArgumentException">
    /// A mesh is null, disposed or of another renderer, or the material belongs to another context. Nothing is drawn then.
    /// </exception>
    public int Draw(SurfaceMaterial material, ReadOnlySpan<GpuSurfaceMesh> meshes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_begun)
        {
            throw new InvalidOperationException("Call Begin before Draw.");
        }

        ArgumentNullException.ThrowIfNull(material);
        material.ThrowIfUnusable();
        if (material.Gl != _gl)
        {
            throw new ArgumentException("The material belongs to another GlApi.", nameof(material));
        }

        foreach (GpuSurfaceMesh mesh in meshes)
        {
            if (mesh is null)
            {
                throw new ArgumentNullException(nameof(meshes));
            }

            ObjectDisposedException.ThrowIf(mesh.IsDisposed, mesh);
            if (mesh.Owner != this)
            {
                throw new ArgumentException("A mesh belongs to another renderer.", nameof(meshes));
            }
        }

        if (material.IsTransparent)
        {
            return DrawSorted(material, meshes);
        }

        ShaderProgram? program = null;
        Places places = default;
        int drawn = 0;
        foreach (GpuSurfaceMesh mesh in meshes)
        {
            if (!InView(mesh, out float x, out float y, out float z))
            {
                continue;
            }

            if (program is null)
            {
                program = Use(material);
                places = new Places(program);
            }

            DrawOne(mesh, places, x, y, z);
            drawn++;
        }

        if (drawn != 0)
        {
            _gl.BindVertexArray(0);
        }

        return drawn;
    }

    private int DrawSorted(SurfaceMaterial material, ReadOnlySpan<GpuSurfaceMesh> meshes)
    {
        if (meshes.Length > _order.Length)
        {
            int size = Math.Max(meshes.Length, _order.Length * 2);
            _depths = new float[size];
            _order = new int[size];
        }

        int count = 0;
        for (int i = 0; i < meshes.Length; i++)
        {
            GpuSurfaceMesh mesh = meshes[i];
            if (InView(mesh, out float x, out float y, out float z))
            {
                Double3 centre = mesh.Bounds.Center;
                // The z of the view: the farther ahead, the lower.
                _depths[count] = (_view[2] * (x + (float)centre.X)) + (_view[6] * (y + (float)centre.Y)) + (_view[10] * (z + (float)centre.Z));
                _order[count++] = i;
            }
        }

        if (count == 0)
        {
            return 0;
        }

        Array.Sort(_depths, _order, 0, count);
        var places = new Places(Use(material));
        _gl.DepthMask(0);
        _gl.Enable(GlConst.Blend);
        _gl.BlendFunc(GlConst.One, GlConst.OneMinusSrcAlpha);
        Double3 eye = _camera.Eye;
        for (int i = 0; i < count; i++)
        {
            GpuSurfaceMesh mesh = meshes[_order[i]];
            Double3 origin = mesh.Origin;
            DrawOne(mesh, places, (float)(origin.X - eye.X), (float)(origin.Y - eye.Y), (float)(origin.Z - eye.Z));
        }

        _gl.BindVertexArray(0);
        _gl.DepthMask(1);
        _gl.Disable(GlConst.Blend);
        return count;
    }

    /// <summary>Whether the mesh has something to draw in view, and its origin relative to the eye.</summary>
    private bool InView(GpuSurfaceMesh mesh, out float x, out float y, out float z)
    {
        Double3 origin = mesh.Origin;
        Double3 eye = _camera.Eye;
        double dx = origin.X - eye.X, dy = origin.Y - eye.Y, dz = origin.Z - eye.Z;
        (x, y, z) = ((float)dx, (float)dy, (float)dz);
        Aabb b = mesh.Bounds;
        return mesh.QuadCount != 0 && _frustum.IntersectsBox((float)(dx + b.Min.X), (float)(dy + b.Min.Y), (float)(dz + b.Min.Z),
            (float)(dx + b.Max.X), (float)(dy + b.Max.Y), (float)(dz + b.Max.Z));
    }

    private void DrawOne(GpuSurfaceMesh mesh, in Places places, float x, float y, float z)
    {
        Double3 origin = mesh.Origin;
        _gl.Uniform3f(places.Offset, x, y, z);
        _gl.Uniform3f(places.World, Wrap(origin.X), Wrap(origin.Y), Wrap(origin.Z));
        _gl.Uniform1f(places.Scale, (float)(mesh.Scale / 256));
        _gl.BindVertexArray(mesh.VertexArray);
        _gl.DrawElements(GlConst.Triangles, mesh.QuadCount * 6, GlConst.UnsignedInt, null);
    }

    /// <summary>Deletes the shared index buffer. Meshes and materials stay, but its meshes can no longer be drawn.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Indices.Dispose();
    }

    private ShaderProgram Use(SurfaceMaterial material)
    {
        _gl.Viewport(0, 0, _camera.Width, _camera.Height);
        _gl.Enable(GlConst.DepthTest);
        _gl.DepthFunc(GlConst.Less);
        _gl.DepthMask(1);
        _gl.Enable(GlConst.CullFace);
        _gl.CullFace(GlConst.Back);
        _gl.Disable(GlConst.Blend);

        ShaderProgram program = material.UseScaled();
        SurfaceMaterial.SetFrame(_gl, program, _camera, _env, _view, _proj);
        fixed (float* tint = _tint)
        {
            _gl.Uniform3fv(program.Uniform("rsPalette[0]"), VoxelShaders.TintCount, tint);
        }

        return program;
    }

    // The uniforms that change with the mesh.
    private readonly struct Places(ShaderProgram program)
    {
        public readonly int Offset = program.Uniform("rsOffset");
        public readonly int World = program.Uniform("rsWorld");
        public readonly int Scale = program.Uniform("rsScale");
    }

    // The place in the world, which positions in the shaders repeat with.
    private static float Wrap(double v) => (float)(v - (Math.Floor(v / WorldPeriod) * WorldPeriod));
}
