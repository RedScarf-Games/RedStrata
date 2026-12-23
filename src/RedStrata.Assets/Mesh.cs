using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets;

// ---------------------------------------------------------------------------------------------
// Mesh (MESH), little endian:
//   u32 version (1), u32 vertexCount, u32 indexCount, u32 submeshCount, u32 textureBytes, u32 solidCount, f32 min[3], f32 max[3]
//   per submesh: u32 firstIndex, u32 indexCount, u8 flags (bit 0: textured, bit 1: double-sided), f32 alphaCutoff, string material (varint length, UTF-8)
//   per solid: f32 min[3], f32 max[3]
//   vertices (28 bytes each), indices (u32 each), then textureBytes of a Texture (TEX ) payload.
// ---------------------------------------------------------------------------------------------

/// <summary>
/// One 28-byte vertex: position in metres, normal scaled to -127..127, one zero byte, float uv (origin at the
/// top left of the texture, which repeats) and colour, packed as r | g&lt;&lt;8 | b&lt;&lt;16 | a&lt;&lt;24. The colour is sRGB encoded like the texels of a
/// texture, so a shader multiplies the two directly; alpha is linear.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly struct MeshVertex
{
    /// <summary>Bytes of one vertex.</summary>
    public const int Size = 28;

    public MeshVertex(float x, float y, float z, sbyte normalX, sbyte normalY, sbyte normalZ, float u, float v, uint color)
    {
        X = x;
        Y = y;
        Z = z;
        NormalX = normalX;
        NormalY = normalY;
        NormalZ = normalZ;
        Reserved = 0;
        U = u;
        V = v;
        Color = color;
    }

    public readonly float X;
    public readonly float Y;
    public readonly float Z;
    public readonly sbyte NormalX;
    public readonly sbyte NormalY;
    public readonly sbyte NormalZ;
    internal readonly byte Reserved;
    public readonly float U;
    public readonly float V;
    public readonly uint Color;
}

/// <summary>A run of triangles that had one material in the source file.</summary>
/// <param name="FirstIndex">Position of the first index in <see cref="MeshAsset.Indices"/>.</param>
/// <param name="IndexCount">Number of indices, a multiple of three.</param>
/// <param name="Material">Material name, empty when the source gives none. Names need not be unique.</param>
/// <param name="Textured">True when the triangles use <see cref="MeshAsset.BaseColorTexture"/>; otherwise draw them with the vertex colour only.</param>
/// <param name="AlphaCutoff">
/// 0 for an opaque submesh: its vertex alpha is 255 and the texture alpha must be ignored. Above 0 (glTF MASK): draw a
/// pixel only when texture alpha times vertex alpha is at least this value.
/// </param>
/// <param name="DoubleSided">True when the triangles are seen from both sides: draw them without culling and turn the normal on back faces.</param>
public readonly record struct MeshSubmesh(
    int FirstIndex, int IndexCount, string Material, bool Textured, float AlphaCutoff = 0, bool DoubleSided = false);

/// <summary>
/// A cooked static model. Triangles are counter-clockwise seen from the front, Y is up and node transforms are already
/// applied. The base colour factor of each material is part of the vertex colours.
/// </summary>
/// <remarks>
/// A node of the source whose name starts with <c>solid:</c> is not drawn: its mesh is a collision box and becomes one of
/// <see cref="Solids"/>. The rule is for that node only; its children follow their own names.
/// </remarks>
public sealed class MeshAsset
{
    public const int MaxVertices = 1_000_000;
    public const int MaxIndices = 4_000_000;
    public const int MaxSubmeshes = 256;
    /// <summary>Most boxes of one model, the number that one object of a solid set may have.</summary>
    public const int MaxSolids = 256;
    /// <summary>Largest width and height of the base colour texture.</summary>
    public const int MaxTextureSize = 4096;
    /// <summary>Longest material name in UTF-8 bytes.</summary>
    public const int MaxMaterialNameBytes = 256;

    private readonly MeshVertex[] _vertices;
    private readonly uint[] _indices;
    private readonly MeshSubmesh[] _submeshes;
    private readonly Aabb[] _solids;

    internal MeshAsset(
        MeshVertex[] vertices, uint[] indices, MeshSubmesh[] submeshes, Aabb[] solids, Aabb bounds, TextureData? texture)
    {
        _solids = solids;
        _vertices = vertices;
        _indices = indices;
        _submeshes = submeshes;
        Bounds = bounds;
        BaseColorTexture = texture;
    }

    public ReadOnlySpan<MeshVertex> Vertices => _vertices;

    /// <summary>The vertices as bytes, <see cref="MeshVertex.Size"/> each, ready for a vertex buffer.</summary>
    public ReadOnlySpan<byte> VertexData => MemoryMarshal.AsBytes<MeshVertex>(_vertices);

    public ReadOnlySpan<uint> Indices => _indices;

    /// <summary>Submeshes in index order; together they cover all indices.</summary>
    public ReadOnlySpan<MeshSubmesh> Submeshes => _submeshes;

    /// <summary>
    /// Collision boxes in the coordinates of the model, from the <c>solid:</c> nodes in the order of the node tree; empty
    /// when there are none. A game moves them to where it puts the model.
    /// </summary>
    public ReadOnlySpan<Aabb> Solids => _solids;

    /// <summary>Smallest box around all vertices, in metres. <see cref="Solids"/> do not count.</summary>
    public Aabb Bounds { get; }

    /// <summary>
    /// One-layer sRGB texture with mips, or null when no material has a texture. Its alpha is meaningful only for submeshes
    /// with an alpha cutoff; when no textured submesh has one, the cooker sets the alpha to 255.
    /// </summary>
    public TextureData? BaseColorTexture { get; }
}

public sealed class MeshLoader : IAssetLoader<MeshAsset>
{
    /// <summary>Version of the cooked layout.</summary>
    public const uint FormatVersion = 1;
    private const byte TexturedFlag = 1;
    private const byte DoubleSidedFlag = 2;

    public uint FourCC => AssetTypes.Mesh;

    public MeshAsset Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        var reader = new ByteReader(data);
        uint version = reader.ReadU32();
        if (version != FormatVersion) throw LoaderSupport.Fail($"Unsupported mesh version {version}.");
        uint vertexCount = reader.ReadU32();
        uint indexCount = reader.ReadU32();
        uint submeshCount = reader.ReadU32();
        uint textureBytes = reader.ReadU32();
        uint solidCount = reader.ReadU32();
        if (vertexCount < 1 || vertexCount > MeshAsset.MaxVertices) throw LoaderSupport.Fail($"Mesh vertex count {vertexCount} out of range.");
        if (indexCount < 3 || indexCount > MeshAsset.MaxIndices || indexCount % 3 != 0)
            throw LoaderSupport.Fail($"Mesh index count {indexCount} out of range.");
        if (submeshCount < 1 || submeshCount > MeshAsset.MaxSubmeshes) throw LoaderSupport.Fail($"Mesh submesh count {submeshCount} out of range.");

        if (solidCount > MeshAsset.MaxSolids) throw LoaderSupport.Fail($"Mesh solid count {solidCount} out of range.");

        var min = new Double3(reader.ReadFiniteF32(), reader.ReadFiniteF32(), reader.ReadFiniteF32());
        var max = new Double3(reader.ReadFiniteF32(), reader.ReadFiniteF32(), reader.ReadFiniteF32());

        var submeshes = new MeshSubmesh[submeshCount];
        uint covered = 0;
        bool anyTextured = false;
        for (int i = 0; i < submeshes.Length; i++)
        {
            uint first = reader.ReadU32();
            uint count = reader.ReadU32();
            byte flags = reader.ReadU8();
            float cutoff = reader.ReadFiniteF32();
            string material = reader.ReadString(MeshAsset.MaxMaterialNameBytes);
            if (first != covered || count < 3 || count % 3 != 0 || count > indexCount - covered)
                throw LoaderSupport.Fail("Mesh submesh range is invalid.");
            if ((flags & ~(TexturedFlag | DoubleSidedFlag)) != 0) throw LoaderSupport.Fail("Unknown mesh submesh flags.");
            if (cutoff < 0) throw LoaderSupport.Fail("Mesh alpha cutoff is negative.");
            covered += count;
            bool textured = (flags & TexturedFlag) != 0;
            anyTextured |= textured;
            submeshes[i] = new MeshSubmesh((int)first, (int)count, material, textured, cutoff, (flags & DoubleSidedFlag) != 0);
        }
        if (covered != indexCount) throw LoaderSupport.Fail("Mesh submeshes do not cover all indices.");
        if (anyTextured != (textureBytes != 0)) throw LoaderSupport.Fail("Mesh texture and submeshes do not agree.");

        var solids = new Aabb[solidCount];
        for (int i = 0; i < solids.Length; i++)
        {
            var low = new Double3(reader.ReadFiniteF32(), reader.ReadFiniteF32(), reader.ReadFiniteF32());
            var high = new Double3(reader.ReadFiniteF32(), reader.ReadFiniteF32(), reader.ReadFiniteF32());
            if (!(low.X < high.X && low.Y < high.Y && low.Z < high.Z)) throw LoaderSupport.Fail("Mesh solid box is empty.");
            solids[i] = new Aabb(low, high);
        }

        // The exact size is checked before the arrays exist.
        long expected = (long)vertexCount * MeshVertex.Size + (long)indexCount * sizeof(uint) + textureBytes;
        if (expected != reader.Remaining) throw LoaderSupport.Fail("Mesh data size mismatch.");

        var vertices = new MeshVertex[vertexCount];
        reader.ReadBytes(vertices.Length * MeshVertex.Size).CopyTo(MemoryMarshal.AsBytes(vertices.AsSpan()));
        CheckVertices(vertices, min, max);

        var indices = new uint[indexCount];
        reader.ReadBytes(indices.Length * sizeof(uint)).CopyTo(MemoryMarshal.AsBytes(indices.AsSpan()));
        foreach (uint index in indices)
        {
            if (index >= vertexCount) throw LoaderSupport.Fail("Mesh index outside the vertices.");
        }

        TextureData? texture = textureBytes == 0 ? null : ReadTexture(reader.ReadBytes((int)textureBytes), info);
        reader.ExpectEnd();
        return new MeshAsset(vertices, indices, submeshes, solids, new Aabb(min, max), texture);
    }

    private static void CheckVertices(ReadOnlySpan<MeshVertex> vertices, Double3 min, Double3 max)
    {
        Double3 low = new(vertices[0].X, vertices[0].Y, vertices[0].Z);
        Double3 high = low;
        foreach (ref readonly MeshVertex v in vertices)
        {
            if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z) || !float.IsFinite(v.U) || !float.IsFinite(v.V))
                throw LoaderSupport.Fail("Mesh vertex is not finite.");
            if (v.Reserved != 0) throw LoaderSupport.Fail("Mesh vertex has a reserved byte set.");
            var p = new Double3(v.X, v.Y, v.Z);
            low = Double3.Min(low, p);
            high = Double3.Max(high, p);
        }
        if (!low.Equals(min) || !high.Equals(max)) throw LoaderSupport.Fail("Mesh bounds do not match the vertices.");
    }

    private static TextureData ReadTexture(ReadOnlySpan<byte> data, AssetInfo info)
    {
        // The texture loader allows much larger textures and arrays than a mesh may carry.
        if (data.Length < 16
            || LoaderSupport.U32(data, 0) > MeshAsset.MaxTextureSize
            || LoaderSupport.U32(data, 4) > MeshAsset.MaxTextureSize
            || LoaderSupport.U16(data, 8) != 1)
        {
            throw LoaderSupport.Fail("Mesh texture is out of range.");
        }
        return new TextureLoader().Parse(data, info);
    }
}
