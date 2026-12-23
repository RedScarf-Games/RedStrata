using System;

namespace RedStrata.Render.GL;

/// <summary>One GPU vertex list (VAO + VBO) for a section. The element buffer is shared and bound into the VAO.</summary>
internal sealed unsafe class GpuMesh
{
    /// <summary>Bytes per vertex of the cube lists, see VoxelShaders.</summary>
    public const int CubeStride = 8;

    /// <summary>Bytes per vertex of the surface list, see SurfaceShaders.</summary>
    public const int SurfaceStride = 16;

    private readonly int _stride;
    private uint _vbo;

    public GpuMesh(int stride = CubeStride) => _stride = stride;

    /// <summary>Vertex array object; zero when the list has never been uploaded.</summary>
    public uint Vao { get; private set; }

    /// <summary>Quads currently uploaded (zero means nothing to draw).</summary>
    public int Quads { get; private set; }

    /// <summary>Replaces the list contents with <paramref name="verts"/> vertices from <paramref name="bytes"/>.</summary>
    public void Upload(GlApi gl, QuadIndexBuffer indices, ReadOnlySpan<byte> bytes, int verts)
    {
        if (verts == 0)
        {
            Quads = 0;
            return;
        }
        if (Vao == 0)
        {
            Create(gl, indices);
        }
        Quads = verts / 4;
        gl.BindBuffer(GlConst.ArrayBuffer, _vbo);
        fixed (byte* p = bytes)
        {
            gl.BufferData(GlConst.ArrayBuffer, (nint)(verts * _stride), p, GlConst.DynamicDraw);
        }
    }

    /// <summary>Draws all uploaded quads as triangles.</summary>
    public void Draw(GlApi gl)
    {
        if (Quads == 0)
        {
            return;
        }
        gl.BindVertexArray(Vao);
        gl.DrawElements(GlConst.Triangles, Quads * 6, GlConst.UnsignedInt, null);
    }

    /// <summary>Deletes the VAO and VBO.</summary>
    public void Delete(GlApi gl)
    {
        if (Vao == 0)
        {
            return;
        }
        uint vao = Vao;
        uint vbo = _vbo;
        gl.DeleteVertexArrays(1, &vao);
        gl.DeleteBuffers(1, &vbo);
        Vao = 0;
        _vbo = 0;
        Quads = 0;
    }

    private void Create(GlApi gl, QuadIndexBuffer indices)
    {
        uint vao = 0;
        uint vbo = 0;
        gl.GenVertexArrays(1, &vao);
        gl.GenBuffers(1, &vbo);
        Vao = vao;
        _vbo = vbo;

        gl.BindVertexArray(vao);
        gl.BindBuffer(GlConst.ArrayBuffer, vbo);
        if (_stride == SurfaceStride)
        {
            SurfaceLayout(gl);
        }
        else
        {
            CubeLayout(gl);
        }
        gl.BindBuffer(GlConst.ElementArrayBuffer, indices.Handle);
        gl.BindVertexArray(0);
    }

    private static void CubeLayout(GlApi gl)
    {
        // v2 layout, see VoxelShaders: pos u8x3 @0, packed @3, layer u16 @4, light+tint u8x2 @6.
        gl.VertexAttribIPointer(0, 3, GlConst.UnsignedByte, CubeStride, null);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribIPointer(1, 1, GlConst.UnsignedByte, CubeStride, (void*)3);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribIPointer(2, 1, GlConst.UnsignedShort, CubeStride, (void*)4);
        gl.EnableVertexAttribArray(2);
        gl.VertexAttribIPointer(3, 2, GlConst.UnsignedByte, CubeStride, (void*)6);
        gl.EnableVertexAttribArray(3);
    }

    internal static void SurfaceLayout(GlApi gl)
    {
        // pos i16x3 @0, layer u16 @6, normal i8x3 @8, flags @11, light+tint+second layer+blend u8x4 @12.
        gl.VertexAttribIPointer(0, 3, GlConst.Short, SurfaceStride, null);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribIPointer(1, 1, GlConst.UnsignedShort, SurfaceStride, (void*)6);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribIPointer(2, 3, GlConst.Byte, SurfaceStride, (void*)8);
        gl.EnableVertexAttribArray(2);
        gl.VertexAttribIPointer(3, 1, GlConst.UnsignedByte, SurfaceStride, (void*)11);
        gl.EnableVertexAttribArray(3);
        gl.VertexAttribIPointer(4, 4, GlConst.UnsignedByte, SurfaceStride, (void*)12);
        gl.EnableVertexAttribArray(4);
    }
}

/// <summary>A resident voxel section: opaque, translucent and surface GPU lists.</summary>
internal sealed class VoxelSection
{
    /// <summary>Creates an empty section record for <paramref name="key"/>.</summary>
    public VoxelSection(VoxelSectionKey key)
    {
        Key = key;
    }

    /// <summary>Section identity.</summary>
    public VoxelSectionKey Key { get; }

    /// <summary>Opaque list.</summary>
    public GpuMesh Opaque { get; } = new();

    /// <summary>Translucent list.</summary>
    public GpuMesh Translucent { get; } = new();

    /// <summary>Surface list of layered land, opaque.</summary>
    public GpuMesh Surface { get; } = new(GpuMesh.SurfaceStride);
}
