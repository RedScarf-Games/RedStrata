using System;

namespace RedStrata.Meshing;

/// <summary>
/// Growable vertex storage for one section mesh, split into opaque and translucent lists of the cube mesher and the list of the
/// surface mesher. Each cube vertex is 8 bytes (see VertexFormat.md). Reused across builds to avoid allocation.
/// </summary>
public sealed class MeshBuffer
{
    /// <summary>Bytes per vertex.</summary>
    public const int VertexBytes = 8;

    private byte[] _opaque = new byte[VertexBytes * 256];
    private byte[] _translucent = new byte[VertexBytes * 64];
    private int _opaqueBytes;
    private int _translucentBytes;

    /// <summary>Number of opaque vertices (4 per quad).</summary>
    public int OpaqueVertexCount => _opaqueBytes / VertexBytes;

    /// <summary>Number of translucent vertices (4 per quad).</summary>
    public int TranslucentVertexCount => _translucentBytes / VertexBytes;

    /// <summary>Packed opaque vertices.</summary>
    public ReadOnlySpan<byte> Opaque => new(_opaque, 0, _opaqueBytes);

    /// <summary>Packed translucent vertices.</summary>
    public ReadOnlySpan<byte> Translucent => new(_translucent, 0, _translucentBytes);

    /// <summary>Quads of an <see cref="ISurfaceMesher"/>. <see cref="SectionMesher"/> only clears it.</summary>
    public SurfaceMesh Surface { get; } = new();

    /// <summary>Nothing to draw in any list.</summary>
    public bool IsEmpty => _opaqueBytes == 0 && _translucentBytes == 0 && Surface.VertexCount == 0;

    /// <summary>Removes all vertices but keeps the storage.</summary>
    public void Clear()
    {
        Surface.Clear();
        _opaqueBytes = 0;
        _translucentBytes = 0;
    }

    /// <summary>Appends one vertex to the opaque or translucent list.</summary>
    internal void Add(bool translucent, byte x, byte y, byte z, byte flags, ushort layer, byte light, byte tint)
    {
        if (translucent)
        {
            Ensure(ref _translucent, _translucentBytes);
            Write(_translucent, _translucentBytes, x, y, z, flags, layer, light, tint);
            _translucentBytes += VertexBytes;
        }
        else
        {
            Ensure(ref _opaque, _opaqueBytes);
            Write(_opaque, _opaqueBytes, x, y, z, flags, layer, light, tint);
            _opaqueBytes += VertexBytes;
        }
    }

    private static void Ensure(ref byte[] array, int used)
    {
        if (used + VertexBytes <= array.Length)
        {
            return;
        }

        Array.Resize(ref array, Math.Max(array.Length * 2, used + VertexBytes));
    }

    private static void Write(byte[] dst, int at, byte x, byte y, byte z, byte flags, ushort layer, byte light, byte tint)
    {
        dst[at] = x;
        dst[at + 1] = y;
        dst[at + 2] = z;
        dst[at + 3] = flags;
        dst[at + 4] = (byte)layer;
        dst[at + 5] = (byte)(layer >> 8);
        dst[at + 6] = light;
        dst[at + 7] = tint;
    }
}
