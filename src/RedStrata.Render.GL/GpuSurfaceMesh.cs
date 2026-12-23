using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>
/// Quads of land in the vertex format of the sections (SurfaceVertex of RedStrata.Meshing, 16 bytes), placed anywhere and scaled, such as one
/// tile of far terrain. Made by <see cref="SurfaceRenderer.CreateMesh"/>, drawn by the same renderer, and filled again as often as needed.
/// </summary>
/// <remarks>
/// <para>Four vertices make a quad, counter-clockwise seen from the front; corners are not shared between quads. A vertex is at
/// <see cref="Origin"/> + position / 256 * <see cref="Scale"/> metres, so scale 1 is the format of the sections (up to 128 m from the origin)
/// and scale 8 reaches 1024 m in steps of 3 cm. Normals are not scaled. Textures of <see cref="SurfaceMaterial.Textured"/> repeat once per metre
/// of the world, whatever the scale.</para>
/// <para><see cref="SetData"/> uploads exactly the bytes it is given, 64 per quad. For a context restore the mesh keeps a copy of them in managed
/// memory, which the next call reuses if it is large enough; the caller need not keep the span.</para>
/// <para>As on land, fog is found at the vertices and interpolated: keep quads small compared with the fog range.</para>
/// </remarks>
public sealed unsafe class GpuSurfaceMesh : IDisposable, IGlResource
{
    /// <summary>Bytes of one vertex.</summary>
    public const int VertexStride = GpuMesh.SurfaceStride;

    /// <summary>Most quads of one mesh: 4 MiB of vertices.</summary>
    public const int MaxQuads = 65536;

    /// <summary>Smallest <see cref="Scale"/>.</summary>
    public const double MinScale = 1.0 / 256;

    /// <summary>Largest <see cref="Scale"/>.</summary>
    public const double MaxScale = 256;

    private readonly GlApi _gl;
    private byte[] _data = [];
    private int _length;
    private uint _buffer;

    internal SurfaceRenderer Owner { get; }

    internal uint VertexArray { get; private set; }

    /// <summary>World position of vertex position zero.</summary>
    public Double3 Origin { get; private set; }

    /// <summary>Factor on the positions: 1 is the format of the sections, where one unit is 1/256 m.</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>Box around the vertices in metres, relative to <see cref="Origin"/>. All zero while the mesh is empty.</summary>
    public Aabb Bounds { get; private set; }

    /// <summary>Quads that are drawn; 0 while the mesh is empty.</summary>
    public int QuadCount => _length / (4 * VertexStride);

    /// <summary>True after <see cref="Dispose"/>.</summary>
    public bool IsDisposed { get; private set; }

    internal GpuSurfaceMesh(SurfaceRenderer owner, GlApi gl)
    {
        Owner = owner;
        _gl = gl;
        Create();
        gl.Register(this);
    }

    /// <summary>Replaces the whole content.</summary>
    /// <param name="origin">World position of vertex position zero.</param>
    /// <param name="scale">See <see cref="Scale"/>: <see cref="MinScale"/> to <see cref="MaxScale"/>.</param>
    /// <param name="vertices">Four vertices per quad, at most <see cref="MaxQuads"/> quads; empty draws nothing.</param>
    /// <exception cref="ArgumentException">A value is out of range. The mesh keeps its old content.</exception>
    public void SetData(Double3 origin, double scale, ReadOnlySpan<byte> vertices)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ObjectDisposedException.ThrowIf(Owner.IsDisposed, Owner);
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z))
        {
            throw new ArgumentException("The origin must be finite.", nameof(origin));
        }

        if (!(scale >= MinScale && scale <= MaxScale))
        {
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "The scale is 1/256 to 256.");
        }

        if (vertices.Length % (4 * VertexStride) != 0 || vertices.Length / (4 * VertexStride) > MaxQuads)
        {
            throw new ArgumentException($"A mesh has at most {MaxQuads} quads of four vertices of {VertexStride} bytes.", nameof(vertices));
        }

        if (vertices.Length > _data.Length)
        {
            _data = new byte[vertices.Length];
        }

        vertices.CopyTo(_data);
        _length = vertices.Length;
        Origin = origin;
        Scale = scale;
        Bounds = Measure(vertices, scale);
        Upload();
    }

    /// <summary>Deletes the GL objects.</summary>
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        _gl.Unregister(this);
        uint vao = VertexArray, buffer = _buffer;
        _gl.DeleteVertexArrays(1, &vao);
        _gl.DeleteBuffers(1, &buffer);
        _data = [];
        _length = 0;
    }

    void IGlResource.Forget() => VertexArray = _buffer = 0;

    void IGlResource.Create(GlApi gl)
    {
        Create();
        Upload();
    }

    private static Aabb Measure(ReadOnlySpan<byte> vertices, double scale)
    {
        if (vertices.IsEmpty)
        {
            return default;
        }

        ReadOnlySpan<short> values = MemoryMarshal.Cast<byte, short>(vertices); // All targets are little endian.
        int minX = short.MaxValue, minY = short.MaxValue, minZ = short.MaxValue;
        int maxX = short.MinValue, maxY = short.MinValue, maxZ = short.MinValue;
        for (int at = 0; at < values.Length; at += VertexStride / sizeof(short))
        {
            minX = Math.Min(minX, values[at]);
            maxX = Math.Max(maxX, values[at]);
            minY = Math.Min(minY, values[at + 1]);
            maxY = Math.Max(maxY, values[at + 1]);
            minZ = Math.Min(minZ, values[at + 2]);
            maxZ = Math.Max(maxZ, values[at + 2]);
        }

        double metres = scale / 256;
        return new Aabb(new Double3(minX * metres, minY * metres, minZ * metres), new Double3(maxX * metres, maxY * metres, maxZ * metres));
    }

    private void Create()
    {
        uint vao = 0, buffer = 0;
        _gl.GenVertexArrays(1, &vao);
        _gl.GenBuffers(1, &buffer);
        VertexArray = vao;
        _buffer = buffer;
        _gl.BindVertexArray(vao);
        _gl.BindBuffer(GlConst.ArrayBuffer, buffer);
        GpuMesh.SurfaceLayout(_gl);
        _gl.BindBuffer(GlConst.ElementArrayBuffer, Owner.Indices.Handle);
        _gl.BindVertexArray(0);
    }

    private void Upload()
    {
        if (_length == 0)
        {
            return;
        }

        // The shared indices grow while a vertex array is bound, because an element buffer belongs to one.
        _gl.BindVertexArray(VertexArray);
        Owner.Indices.EnsureQuads(QuadCount);
        _gl.BindVertexArray(0);
        _gl.BindBuffer(GlConst.ArrayBuffer, _buffer);
        fixed (byte* p = _data)
        {
            _gl.BufferData(GlConst.ArrayBuffer, _length, p, GlConst.DynamicDraw);
        }
    }
}
