using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>Triangles that do not change, drawn many times by <see cref="MeshRenderer"/>.</summary>
/// <remarks>
/// <para>A vertex is 28 bytes, little endian: at 0 the position, three floats in metres; at 12 the normal, three signed bytes of length 127, and
/// a zero byte; at 16 u and v, two floats; at 24 the colour, RGBA8. Three indices make a triangle, counter-clockwise seen from the front;
/// back faces are drawn only by a
/// material with <see cref="SurfaceMaterial.DoubleSided"/>. Y is up.</para>
/// <para>For a context restore the mesh keeps a copy of the vertices (28 bytes each) and of the indices (2 bytes each up to 65536 vertices,
/// else 4) in managed memory until it is disposed; the caller need not keep the spans.</para>
/// </remarks>
public sealed unsafe class StaticMesh : IDisposable, IGlResource
{
    /// <summary>Bytes of one vertex.</summary>
    public const int VertexStride = 28;

    /// <summary>Most vertices of one mesh.</summary>
    public const int MaxVertices = 1_000_000;

    /// <summary>Most indices of one mesh.</summary>
    public const int MaxIndices = 4_000_000;

    // Room for bounds that were rounded differently from the positions.
    private const double BoundsSlack = 0.001;

    private readonly GlApi _gl;
    private byte[] _vertexData; // For a context restore.
    private byte[] _indexData;
    private uint _vertexBuffer;
    private uint _indexBuffer;

    /// <summary>Number of vertices.</summary>
    public int VertexCount { get; }

    /// <summary>Number of indices, three per triangle.</summary>
    public int IndexCount { get; }

    /// <summary>Box around all positions, in the space of the mesh.</summary>
    public Aabb Bounds { get; }

    internal GlApi Gl => _gl;

    internal uint VertexArray { get; private set; }

    internal uint IndexType => VertexCount <= 65536 ? GlConst.UnsignedShort : GlConst.UnsignedInt;

    internal bool IsDisposed { get; private set; }

    /// <summary>Checks the data and uploads it. Requires a current GL context.</summary>
    /// <param name="gl">The context.</param>
    /// <param name="vertices">Vertices in the layout of the class remarks.</param>
    /// <param name="indices">Vertex numbers, three per triangle.</param>
    /// <param name="bounds">Box around all positions; culling relies on it.</param>
    /// <exception cref="ArgumentException">A count, an index, a position or the bounds are not valid. Nothing was uploaded.</exception>
    public StaticMesh(GlApi gl, ReadOnlySpan<byte> vertices, ReadOnlySpan<uint> indices, Aabb bounds)
    {
        ArgumentNullException.ThrowIfNull(gl);
        if (vertices.Length == 0 || vertices.Length % VertexStride != 0 || vertices.Length / VertexStride > MaxVertices)
        {
            throw new ArgumentException($"A mesh has 1 to {MaxVertices} vertices of {VertexStride} bytes.", nameof(vertices));
        }

        if (indices.Length == 0 || indices.Length % 3 != 0 || indices.Length > MaxIndices)
        {
            throw new ArgumentException($"A mesh has 3 to {MaxIndices} indices, three per triangle.", nameof(indices));
        }

        if (!IsFinite(bounds.Min) || !IsFinite(bounds.Max)
            || !(bounds.Min.X <= bounds.Max.X && bounds.Min.Y <= bounds.Max.Y && bounds.Min.Z <= bounds.Max.Z))
        {
            throw new ArgumentException("The bounds must be finite and not inside out.", nameof(bounds));
        }

        VertexCount = vertices.Length / VertexStride;
        IndexCount = indices.Length;
        Bounds = bounds;
        Aabb allowed = bounds.Expand(BoundsSlack);
        for (int at = 0; at < vertices.Length; at += VertexStride)
        {
            var p = new Double3(
                BinaryPrimitives.ReadSingleLittleEndian(vertices[at..]),
                BinaryPrimitives.ReadSingleLittleEndian(vertices[(at + 4)..]),
                BinaryPrimitives.ReadSingleLittleEndian(vertices[(at + 8)..]));
            // False for NaN as well.
            if (!(p.X >= allowed.Min.X && p.X <= allowed.Max.X && p.Y >= allowed.Min.Y && p.Y <= allowed.Max.Y
                && p.Z >= allowed.Min.Z && p.Z <= allowed.Max.Z))
            {
                throw new ArgumentException($"Vertex {at / VertexStride} is not finite or outside the bounds.", nameof(vertices));
            }

            if (!float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(vertices[(at + 16)..]))
                || !float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(vertices[(at + 20)..])))
            {
                throw new ArgumentException($"Vertex {at / VertexStride} has a uv that is not finite.", nameof(vertices));
            }
        }

        foreach (uint index in indices)
        {
            if (index >= (uint)VertexCount)
            {
                throw new ArgumentException($"Index {index} has no vertex.", nameof(indices));
            }
        }

        _gl = gl;
        _vertexData = vertices.ToArray();
        if (IndexType == GlConst.UnsignedShort)
        {
            _indexData = new byte[indices.Length * sizeof(ushort)];
            Span<ushort> narrow = MemoryMarshal.Cast<byte, ushort>(_indexData.AsSpan());
            for (int i = 0; i < indices.Length; i++)
            {
                narrow[i] = (ushort)indices[i];
            }
        }
        else
        {
            _indexData = MemoryMarshal.AsBytes(indices).ToArray();
        }

        Upload();
        gl.Register(this);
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
        uint vao = VertexArray, vertices = _vertexBuffer, indices = _indexBuffer;
        _gl.DeleteVertexArrays(1, &vao);
        _gl.DeleteBuffers(1, &vertices);
        _gl.DeleteBuffers(1, &indices);
        _vertexData = [];
        _indexData = [];
    }

    void IGlResource.Forget() => VertexArray = _vertexBuffer = _indexBuffer = 0;

    void IGlResource.Create(GlApi gl) => Upload();

    private static bool IsFinite(Double3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private void Upload()
    {
        uint vao = 0, vertices = 0, indices = 0;
        _gl.GenVertexArrays(1, &vao);
        _gl.GenBuffers(1, &vertices);
        _gl.GenBuffers(1, &indices);
        VertexArray = vao;
        _vertexBuffer = vertices;
        _indexBuffer = indices;

        _gl.BindVertexArray(vao);
        _gl.BindBuffer(GlConst.ArrayBuffer, vertices);
        fixed (byte* p = _vertexData)
        {
            _gl.BufferData(GlConst.ArrayBuffer, _vertexData.Length, p, GlConst.StaticDraw);
        }

        _gl.VertexAttribPointer(0, 3, GlConst.Float, 0, VertexStride, (void*)0);
        _gl.VertexAttribPointer(1, 3, GlConst.Byte, 0, VertexStride, (void*)12);
        _gl.VertexAttribPointer(2, 2, GlConst.Float, 0, VertexStride, (void*)16);
        _gl.VertexAttribPointer(3, 4, GlConst.UnsignedByte, 1, VertexStride, (void*)24);
        for (uint i = 0; i < 4; i++)
        {
            _gl.EnableVertexAttribArray(i);
        }

        // The instance attributes; MeshRenderer points them at its buffer for every draw.
        for (uint i = 4; i < 8; i++)
        {
            _gl.EnableVertexAttribArray(i);
            _gl.VertexAttribDivisor(i, 1);
        }

        _gl.BindBuffer(GlConst.ElementArrayBuffer, indices);
        fixed (byte* p = _indexData)
        {
            _gl.BufferData(GlConst.ElementArrayBuffer, _indexData.Length, p, GlConst.StaticDraw);
        }

        _gl.BindVertexArray(0);
    }
}
