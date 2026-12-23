using System;
using System.Collections.Generic;

namespace RedStrata.Render.GL;

/// <summary>
/// Draws voxel sections and block outlines with OpenGL 3.3 core or OpenGL ES 3.0. Owns its GL objects; not thread-safe.
/// Section meshes are not kept in memory: a context restore drops them all and raises <see cref="ResetCount"/>.
/// </summary>
public sealed unsafe partial class VoxelRenderer : IDisposable, IGlResource
{
    private const uint GlSubpixelBits = 0x0D50;

    private readonly GlApi _gl;
    private readonly QuadIndexBuffer _indices;
    private readonly ShaderProgram _voxel;
    private readonly ShaderProgram _outline;
    private SurfaceMaterial? _defaultSurface; // Made for the first surface list that needs it.
    private SurfaceMaterial? _surfaceMaterial;
    private readonly Dictionary<VoxelSectionKey, VoxelSection> _sections = new();
    private uint _outlineVao;
    private uint _outlineVbo;
    private uint _overlayVao;
    private readonly ShaderProgram _overlay;
    private GlTextureArray? _atlas;
    private GlTextureArray? _fallback;
    private readonly float[] _tint = new float[VoxelShaders.TintCount * 3];
    private readonly double _overlap; // pixels
    private bool _disposed;

    /// <summary>The GL functions this renderer uses.</summary>
    public GlApi Gl => _gl;

    /// <summary>Number of resident sections.</summary>
    public int SectionCount => _sections.Count;

    /// <summary>
    /// Grows each time a context restore drops all sections. Whoever uploads sections
    /// watches it and calls <see cref="SetSection(int, int, int, ReadOnlySpan{byte}, int, ReadOnlySpan{byte}, int, ReadOnlySpan{byte}, int)"/> again for everything it shows.
    /// </summary>
    public int ResetCount { get; private set; }

    /// <summary>
    /// Creates the shaders of the cubes, the shared index buffer and the outline mesh. Requires a current GL context. The program of the default
    /// surface material is compiled when the first section with a surface list arrives.
    /// </summary>
    public VoxelRenderer(GlApi gl)
    {
        _gl = gl;
        _indices = new QuadIndexBuffer(gl);
        try
        {
            _voxel = new ShaderProgram(gl, VoxelShaders.VertexSource, VoxelShaders.FragmentSource);
            _outline = new ShaderProgram(gl, VoxelShaders.OutlineVertexSource, VoxelShaders.OutlineFragmentSource);
            _overlay = new ShaderProgram(gl, VoxelShaders.OverlayVertexSource, VoxelShaders.OverlayFragmentSource);
        }
        catch
        {
            _outline?.Dispose();
            _voxel?.Dispose();
            _indices.Dispose();
            throw;
        }

        int bits = 0;
        gl.GetIntegerv(GlSubpixelBits, &bits);
        _overlap = OverlapPixels(bits);
        CreateVertexArrays();
        for (int i = 0; i < _tint.Length; i++)
        {
            _tint[i] = 1f;
        }
        gl.Register(this);
    }

    /// <summary>
    /// How far quads reach over their edges. The card rounds corners to 1/2^bits pixels, so 4 of these close the gaps, also where the face is
    /// seen at an angle. OpenGL promises 4 bits, usual are 8.
    /// </summary>
    internal static double OverlapPixels(int subpixelBits) => 4.0 / (1 << Math.Clamp(subpixelBits, 5, 8));

    void IGlResource.Forget()
    {
        // The old names died with the old context, so nothing is deleted.
        _sections.Clear();
        Array.Clear(_sortItems);
        _outlineVao = _outlineVbo = _overlayVao = 0;
        ResetCount++;
    }

    void IGlResource.Create(GlApi gl) => CreateVertexArrays();

    private void CreateVertexArrays()
    {
        uint ovao = 0;
        _gl.GenVertexArrays(1, &ovao);
        _overlayVao = ovao;
        CreateOutlineMesh();
    }

    /// <summary>Sets the block texture array sampled on unit 0. The renderer does not own it. Null restores the white fallback.</summary>
    public void SetTextures(GlTextureArray? atlas)
    {
        _atlas = atlas;
    }

    /// <summary>
    /// How the surface lists look. Null, the default, is <see cref="SurfaceMaterial.Textured"/> with the atlas of <see cref="SetTextures"/>.
    /// The renderer does not own the material.
    /// </summary>
    /// <exception cref="ArgumentException">The material is transparent or belongs to another context.</exception>
    public SurfaceMaterial? SurfaceMaterial
    {
        get => _surfaceMaterial;
        set
        {
            if (value != null)
            {
                if (value.Gl != _gl)
                {
                    throw new ArgumentException("The material belongs to another GlApi.", nameof(value));
                }
                value.ThrowIfUnusable();
                if (value.IsTransparent)
                {
                    throw new ArgumentException("Land is opaque: a transparent material cannot draw it.", nameof(value));
                }
            }
            _surfaceMaterial = value;
        }
    }

    /// <summary>Sets the 16-entry tint palette as 48 floats (r,g,b per entry). Entry 0 is forced to white.</summary>
    public void SetTintPalette(ReadOnlySpan<float> rgb16)
    {
        if (rgb16.Length < _tint.Length)
        {
            throw new ArgumentException("Tint palette needs 48 floats.", nameof(rgb16));
        }
        rgb16.Slice(0, _tint.Length).CopyTo(_tint);
        _tint[0] = 1f;
        _tint[1] = 1f;
        _tint[2] = 1f;
    }

    private void BindAtlas(GlTextureArray? atlas) => OrWhite(atlas).Bind(0);

    private GlTextureArray OrWhite(GlTextureArray? atlas)
    {
        if (atlas == null)
        {
            if (_fallback == null)
            {
                _fallback = new GlTextureArray(_gl, 1, 1, 1, 1);
                _fallback.Upload(0, 0, new byte[] { 255, 255, 255, 255 });
            }
            atlas = _fallback;
        }
        return atlas;
    }

    /// <summary>
    /// Uploads or replaces a section without a surface list. Vertex counts must be multiples of 4 (8 bytes per vertex).
    /// Zero vertices in both lists removes the section.
    /// </summary>
    public void SetSection(int cx, int sy, int cz, ReadOnlySpan<byte> opaque, int opaqueVerts,
        ReadOnlySpan<byte> translucent, int translucentVerts) =>
        SetSection(cx, sy, cz, opaque, opaqueVerts, translucent, translucentVerts, default, 0);

    /// <summary>
    /// Uploads or replaces a section. Vertex counts must be multiples of 4: 8 bytes per vertex of the cube lists, 16 bytes per
    /// vertex of the surface list (SurfaceVertex of RedStrata.Meshing), which is opaque and drawn after the opaque cubes.
    /// Zero vertices in all lists removes the section.
    /// </summary>
    public void SetSection(int cx, int sy, int cz, ReadOnlySpan<byte> opaque, int opaqueVerts,
        ReadOnlySpan<byte> translucent, int translucentVerts, ReadOnlySpan<byte> surface, int surfaceVerts)
    {
        ValidateList(opaque, opaqueVerts, GpuMesh.CubeStride, nameof(opaque));
        ValidateList(translucent, translucentVerts, GpuMesh.CubeStride, nameof(translucent));
        ValidateList(surface, surfaceVerts, GpuMesh.SurfaceStride, nameof(surface));
        if (opaqueVerts == 0 && translucentVerts == 0 && surfaceVerts == 0)
        {
            RemoveSection(cx, sy, cz);
            return;
        }
        var key = new VoxelSectionKey(cx, sy, cz);
        if (!_sections.TryGetValue(key, out VoxelSection? section))
        {
            section = new VoxelSection(key);
        }
        if (surfaceVerts != 0 && _surfaceMaterial == null)
        {
            _defaultSurface ??= SurfaceMaterial.RendererDefault(_gl);
        }
        _indices.EnsureQuads(Math.Max(surfaceVerts, Math.Max(opaqueVerts, translucentVerts)) / 4);
        section.Opaque.Upload(_gl, _indices, opaque, opaqueVerts);
        section.Translucent.Upload(_gl, _indices, translucent, translucentVerts);
        section.Surface.Upload(_gl, _indices, surface, surfaceVerts);
        _sections[key] = section;
    }

    /// <summary>Deletes a section's GPU objects if it is resident.</summary>
    public void RemoveSection(int cx, int sy, int cz)
    {
        if (!_sections.Remove(new VoxelSectionKey(cx, sy, cz), out VoxelSection? s))
        {
            return;
        }
        s.Opaque.Delete(_gl);
        s.Translucent.Delete(_gl);
        s.Surface.Delete(_gl);
    }

    /// <summary>Removes every section.</summary>
    public void Clear()
    {
        foreach (VoxelSection s in _sections.Values)
        {
            s.Opaque.Delete(_gl);
            s.Translucent.Delete(_gl);
            s.Surface.Delete(_gl);
        }
        _sections.Clear();
    }

    /// <summary>Releases all GL objects owned by the renderer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _gl.Unregister(this);
        Clear();
        _indices.Dispose();
        _voxel.Dispose();
        _outline.Dispose();
        _overlay.Dispose();
        _defaultSurface?.Dispose();
        _fallback?.Dispose();
        uint ovao = _overlayVao;
        _gl.DeleteVertexArrays(1, &ovao);
        uint vao = _outlineVao;
        uint vbo = _outlineVbo;
        _gl.DeleteVertexArrays(1, &vao);
        _gl.DeleteBuffers(1, &vbo);
    }

    private static void ValidateList(ReadOnlySpan<byte> bytes, int verts, int stride, string name)
    {
        if (verts < 0 || verts % 4 != 0)
        {
            throw new ArgumentOutOfRangeException(name, "Vertex count must be a non-negative multiple of 4.");
        }
        if ((long)verts * stride > bytes.Length)
        {
            throw new ArgumentException("Byte span is shorter than the vertex count requires.", name);
        }
    }

    private void CreateOutlineMesh()
    {
        float[] pts = new float[72];
        int n = 0;
        for (int i = 0; i < 8; i++)
        {
            for (int b = 0; b < 3; b++)
            {
                int j = i ^ (1 << b);
                if (j < i)
                {
                    continue;
                }
                for (int k = 0; k < 2; k++)
                {
                    int c = k == 0 ? i : j;
                    pts[n++] = c & 1;
                    pts[n++] = (c >> 1) & 1;
                    pts[n++] = (c >> 2) & 1;
                }
            }
        }

        uint vao = 0;
        uint vbo = 0;
        _gl.GenVertexArrays(1, &vao);
        _gl.GenBuffers(1, &vbo);
        _outlineVao = vao;
        _outlineVbo = vbo;
        _gl.BindVertexArray(vao);
        _gl.BindBuffer(GlConst.ArrayBuffer, vbo);
        fixed (float* p = pts)
        {
            _gl.BufferData(GlConst.ArrayBuffer, (nint)(pts.Length * sizeof(float)), p, GlConst.StaticDraw);
        }
        _gl.VertexAttribPointer(0, 3, GlConst.Float, 0, 3 * sizeof(float), null);
        _gl.EnableVertexAttribArray(0);
        _gl.BindVertexArray(0);
    }
}
