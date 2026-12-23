using System;
using System.Runtime.InteropServices;

namespace RedStrata.Meshing;

/// <summary>Quads of a surface mesher for one section. Reused across builds; it allocates only to grow.</summary>
public sealed class SurfaceMesh
{
    private SurfaceVertex[] _vertices = [];
    private int _count;

    /// <summary>Number of vertices, 4 per quad.</summary>
    public int VertexCount => _count;

    /// <summary>The vertices, 4 per quad. Valid until the next change.</summary>
    public ReadOnlySpan<SurfaceVertex> Vertices => new(_vertices, 0, _count);

    /// <summary>The same as bytes for the graphics card, <see cref="SurfaceVertex.Bytes"/> per vertex.</summary>
    public ReadOnlySpan<byte> Bytes => MemoryMarshal.AsBytes(Vertices);

    /// <summary>
    /// Adds a quad whose corners go counter-clockwise when seen from the front. It is drawn as the triangles a b c and a c d.
    /// </summary>
    public void Quad(in SurfaceVertex a, in SurfaceVertex b, in SurfaceVertex c, in SurfaceVertex d)
    {
        if (_count + 4 > _vertices.Length)
        {
            Array.Resize(ref _vertices, Math.Max(256, _vertices.Length * 2));
        }

        Span<SurfaceVertex> to = _vertices.AsSpan(_count, 4);
        (to[0], to[1], to[2], to[3]) = (a, b, c, d);
        _count += 4;
    }

    /// <summary>Removes all vertices but keeps the storage.</summary>
    public void Clear() => _count = 0;
}
