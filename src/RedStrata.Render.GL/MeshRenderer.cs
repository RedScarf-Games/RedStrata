using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>
/// Draws many instances of a <see cref="StaticMesh"/> with a <see cref="SurfaceMaterial"/>, with the light and the fog of the land.
/// Owns its GL objects; not thread-safe.
/// </summary>
/// <remarks>
/// Each frame: <see cref="Begin"/>, then <c>Draw</c> once per mesh and material, best after the opaque land. Instances outside the view
/// are dropped one by one. With an opaque material nothing is sorted or blended: a pixel is drawn or, with alpha below 0.5, not.
/// A material of <see cref="SurfaceMaterial.Transparent"/> blends, after all opaque things: the instances of one <c>Draw</c> are drawn from the
/// farthest to the nearest, but not those of different calls (so not the submeshes of a model against each other) and not the triangles of a mesh.
/// </remarks>
public sealed unsafe class MeshRenderer : IDisposable, IGlResource
{
    /// <summary>Most instances of one <c>Draw</c>.</summary>
    public const int MaxInstances = 65536;

    private const double WorldPeriod = 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct Instance
    {
        public float X, Y, Z;                // relative to the eye
        public float WorldX, WorldY, WorldZ; // modulo 1024 m
        public float Cos, Sin, Scale;
        public byte R, G, B, Light;
    }

    private readonly GlApi _gl;
    private Instance[] _instances = new Instance[64];
    private float[] _depths = []; // Of transparent draws only, as long as _instances.
    private uint _buffer;
    private Camera _camera;
    private RenderEnvironment _env;
    private Mat4 _view;
    private Mat4 _proj;
    private Frustum _frustum;
    private bool _begun;
    private bool _disposed;

    /// <summary>Requires a current GL context.</summary>
    public MeshRenderer(GlApi gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        CreateBuffer();
        gl.Register(this);
    }

    /// <summary>
    /// Compiles what this renderer needs of the material now, not at its first draw: for a loading screen or a check of all materials.
    /// </summary>
    /// <exception cref="InvalidOperationException">The material does not compile or link.</exception>
    /// <exception cref="ArgumentException">The material belongs to another context.</exception>
    public void Prepare(SurfaceMaterial material)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(material);
        material.ThrowIfUnusable();
        if (material.Gl != _gl)
        {
            throw new ArgumentException("The material belongs to another GlApi.", nameof(material));
        }

        material.PrepareMesh();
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
    /// Draws the instances that are in view into the bound framebuffer. Sets the viewport, depth test and depth writes, back face culling and
    /// no blending. A <see cref="SurfaceMaterial.DoubleSided"/> material is drawn without culling, which is on again afterwards. A transparent
    /// material is drawn with blending and without depth writes; depth writes are on and blending is off again afterwards.
    /// </summary>
    /// <returns>Number of instances drawn.</returns>
    /// <exception cref="ArgumentException">
    /// There are more than <see cref="MaxInstances"/>, an instance has a value that is not finite or a negative scale, or the mesh or the
    /// material belongs to another context. Nothing is drawn then.
    /// </exception>
    public int Draw(StaticMesh mesh, SurfaceMaterial material, ReadOnlySpan<MeshInstance> instances)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return Draw(mesh, material, instances, 0, mesh.IndexCount);
    }

    /// <summary>
    /// Like <see cref="Draw(StaticMesh, SurfaceMaterial, ReadOnlySpan{MeshInstance})"/> for a part of the triangles, such as one submesh with its
    /// own material. Instances are dropped by the bounds of the whole mesh.
    /// </summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="material">The look of these triangles.</param>
    /// <param name="instances">The placements.</param>
    /// <param name="firstIndex">The first index to draw, a multiple of three.</param>
    /// <param name="indexCount">Number of indices, a positive multiple of three.</param>
    /// <returns>Number of instances drawn.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The range is not whole triangles of the mesh. Nothing is drawn then.</exception>
    public int Draw(StaticMesh mesh, SurfaceMaterial material, ReadOnlySpan<MeshInstance> instances, int firstIndex, int indexCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_begun)
        {
            throw new InvalidOperationException("Call Begin before Draw.");
        }

        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(material);
        ObjectDisposedException.ThrowIf(mesh.IsDisposed, mesh);
        material.ThrowIfUnusable();
        if (mesh.Gl != _gl || material.Gl != _gl)
        {
            throw new ArgumentException("The mesh or the material belongs to another GlApi.");
        }

        if (instances.Length > MaxInstances)
        {
            throw new ArgumentException($"One draw takes at most {MaxInstances} instances.", nameof(instances));
        }

        if (firstIndex < 0 || firstIndex % 3 != 0 || firstIndex >= mesh.IndexCount)
        {
            throw new ArgumentOutOfRangeException(nameof(firstIndex), firstIndex, "A range starts at a triangle of the mesh.");
        }

        if (indexCount <= 0 || indexCount % 3 != 0 || indexCount > mesh.IndexCount - firstIndex)
        {
            throw new ArgumentOutOfRangeException(nameof(indexCount), indexCount, "A range is whole triangles inside the mesh.");
        }

        bool blend = material.IsTransparent;
        int count = Collect(mesh.Bounds, instances, blend);
        if (count == 0)
        {
            return 0;
        }

        _gl.Viewport(0, 0, _camera.Width, _camera.Height);
        _gl.Enable(GlConst.DepthTest);
        _gl.DepthFunc(GlConst.Less);
        _gl.DepthMask(blend ? (byte)0 : (byte)1);
        if (material.DoubleSided)
        {
            _gl.Disable(GlConst.CullFace);
        }
        else
        {
            _gl.Enable(GlConst.CullFace);
        }

        _gl.CullFace(GlConst.Back);
        if (blend)
        {
            _gl.Enable(GlConst.Blend);
            _gl.BlendFunc(GlConst.One, GlConst.OneMinusSrcAlpha);
        }
        else
        {
            _gl.Disable(GlConst.Blend);
        }

        ShaderProgram program = material.UseMesh();
        SurfaceMaterial.SetFrame(_gl, program, _camera, _env, _view, _proj);

        _gl.BindVertexArray(mesh.VertexArray);
        _gl.BindBuffer(GlConst.ArrayBuffer, _buffer);
        int stride = sizeof(Instance);
        fixed (Instance* p = _instances)
        {
            _gl.BufferData(GlConst.ArrayBuffer, (nint)count * stride, p, GlConst.StreamDraw);
        }

        _gl.VertexAttribPointer(4, 3, GlConst.Float, 0, stride, (void*)0);
        _gl.VertexAttribPointer(5, 3, GlConst.Float, 0, stride, (void*)12);
        _gl.VertexAttribPointer(6, 3, GlConst.Float, 0, stride, (void*)24);
        _gl.VertexAttribIPointer(7, 4, GlConst.UnsignedByte, stride, (void*)36);
        nint start = (nint)firstIndex * (mesh.IndexType == GlConst.UnsignedShort ? sizeof(ushort) : sizeof(uint));
        _gl.DrawElementsInstanced(GlConst.Triangles, indexCount, mesh.IndexType, (void*)start, count);
        _gl.BindVertexArray(0);
        if (material.DoubleSided)
        {
            _gl.Enable(GlConst.CullFace);
        }

        if (blend)
        {
            _gl.DepthMask(1);
            _gl.Disable(GlConst.Blend);
        }

        return count;
    }

    /// <summary>Deletes the instance buffer. Meshes and materials stay.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gl.Unregister(this);
        uint buffer = _buffer;
        _gl.DeleteBuffers(1, &buffer);
    }

    void IGlResource.Forget() => _buffer = 0;

    void IGlResource.Create(GlApi gl) => CreateBuffer();

    private void CreateBuffer()
    {
        uint buffer = 0;
        _gl.GenBuffers(1, &buffer);
        _buffer = buffer;
    }

    /// <summary>Checks all instances and writes those in view, relative to the eye. All differences of positions are made in double.</summary>
    private int Collect(in Aabb bounds, ReadOnlySpan<MeshInstance> instances, bool sort)
    {
        if (instances.Length > _instances.Length)
        {
            _instances = new Instance[Math.Min(MaxInstances, Math.Max(instances.Length, _instances.Length * 2))];
        }

        if (sort && _depths.Length < _instances.Length)
        {
            _depths = new float[_instances.Length];
        }

        Double3 eye = _camera.Eye;
        Double3 centre = bounds.Center;
        Double3 half = bounds.Size * 0.5;
        int count = 0;
        for (int i = 0; i < instances.Length; i++)
        {
            ref readonly MeshInstance m = ref instances[i];
            Double3 position = m.Position;
            double scale = m.Scale;
            if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z)
                || !double.IsFinite(m.Yaw) || !double.IsFinite(scale) || scale < 0)
            {
                throw new ArgumentException($"Instance {i} has a value that is not finite or a negative scale.", nameof(instances));
            }

            if (scale == 0)
            {
                continue;
            }

            (double sin, double cos) = Math.SinCos(m.Yaw);
            double x = position.X - eye.X, y = position.Y - eye.Y, z = position.Z - eye.Z;
            double cx = x + (scale * ((centre.X * cos) + (centre.Z * sin)));
            double cy = y + (scale * centre.Y);
            double cz = z + (scale * ((centre.Z * cos) - (centre.X * sin)));
            double hx = scale * ((half.X * Math.Abs(cos)) + (half.Z * Math.Abs(sin)));
            double hy = scale * half.Y;
            double hz = scale * ((half.X * Math.Abs(sin)) + (half.Z * Math.Abs(cos)));
            if (!_frustum.IntersectsBox((float)(cx - hx), (float)(cy - hy), (float)(cz - hz),
                (float)(cx + hx), (float)(cy + hy), (float)(cz + hz)))
            {
                continue;
            }

            if (sort)
            {
                // The z of the view: the farther ahead, the lower.
                _depths[count] = (_view[2] * (float)cx) + (_view[6] * (float)cy) + (_view[10] * (float)cz);
            }

            _instances[count++] = new Instance
            {
                X = (float)x,
                Y = (float)y,
                Z = (float)z,
                WorldX = Wrap(position.X),
                WorldY = Wrap(position.Y),
                WorldZ = Wrap(position.Z),
                Cos = (float)cos,
                Sin = (float)sin,
                Scale = (float)scale,
                R = (byte)(m.Tint >> 16),
                G = (byte)(m.Tint >> 8),
                B = (byte)m.Tint,
                Light = m.Light,
            };
        }

        if (sort)
        {
            Array.Sort(_depths, _instances, 0, count);
        }

        return count;
    }

    private static float Wrap(double v) => (float)(v - (Math.Floor(v / WorldPeriod) * WorldPeriod));
}
