using System;

namespace RedStrata.Render.GL;

/// <summary>
/// Draws a sky gradient plus sun and moon billboards, without touching the depth buffer. The gradient has the sky colour of the
/// environment at the horizon, like terrain in full fog, and is deeper towards the zenith. Call it between
/// <see cref="VoxelRenderer.BeginFrame"/> and <see cref="VoxelRenderer.Render"/> with clear: false.
/// In a parallel view the whole sky has the colour of the view direction, the sky colour when looking level or down, and has no sun or
/// moon: they are infinitely far away and no line of sight but the exact one would meet them.
/// </summary>
public sealed unsafe class SkyRenderer : IDisposable, IGlResource
{
    private const float Distance = 100f;
    private const float HalfSize = 14f;
    private const int FloatsPerVertex = 5;
    private const int BillboardVertices = 12;

    private readonly GlApi _gl;
    private readonly ShaderProgram _billboard;
    private readonly ShaderProgram _gradient;
    private uint _billboardVao;
    private uint _billboardVbo;
    private uint _gradientVao;
    private uint _gradientVbo;
    private bool _disposed;

    /// <summary>Creates the sky renderer. Requires a current GL context.</summary>
    public SkyRenderer(GlApi gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _billboard = new ShaderProgram(gl, EntityShaders.SkyVertexSource, EntityShaders.SkyFragmentSource);
        try
        {
            _gradient = new ShaderProgram(gl, EntityShaders.GradientVertexSource, EntityShaders.GradientFragmentSource);
        }
        catch
        {
            _billboard.Dispose();
            throw;
        }

        CreateBuffers();
        gl.Register(this);
    }

    // The old names died with the old context.
    void IGlResource.Forget() => _billboardVao = _billboardVbo = _gradientVao = _gradientVbo = 0;

    void IGlResource.Create(GlApi gl) => CreateBuffers();

    private void CreateBuffers()
    {
        GlApi gl = _gl;
        uint vao;
        uint vbo;
        gl.GenVertexArrays(1, &vao);
        gl.GenBuffers(1, &vbo);
        _billboardVao = vao;
        _billboardVbo = vbo;
        gl.BindVertexArray(vao);
        gl.BindBuffer(GlConst.ArrayBuffer, vbo);
        gl.BufferData(GlConst.ArrayBuffer, BillboardVertices * FloatsPerVertex * sizeof(float), null, GlConst.DynamicDraw);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 3, GlConst.Float, 0, FloatsPerVertex * sizeof(float), (void*)0);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(1, 2, GlConst.Float, 0, FloatsPerVertex * sizeof(float), (void*)12);

        gl.GenVertexArrays(1, &vao);
        gl.GenBuffers(1, &vbo);
        _gradientVao = vao;
        _gradientVbo = vbo;
        gl.BindVertexArray(vao);
        gl.BindBuffer(GlConst.ArrayBuffer, vbo);
        float* quad = stackalloc float[12] { -1f, -1f, 1f, -1f, 1f, 1f, -1f, -1f, 1f, 1f, -1f, 1f };
        gl.BufferData(GlConst.ArrayBuffer, 12 * sizeof(float), quad, GlConst.StaticDraw);
        gl.EnableVertexAttribArray(0);
        gl.VertexAttribPointer(0, 2, GlConst.Float, 0, 2 * sizeof(float), (void*)0);
        gl.BindVertexArray(0);
    }

    /// <summary>
    /// Draws the sky. <paramref name="sunAngle01"/>: 0 = sunrise (east, +X), 0.25 = noon, 0.5 = sunset; the moon is opposite.
    /// Leaves the state of <see cref="VoxelRenderer.BeginFrame"/>: depth test and writes on, culling on, blending off.
    /// </summary>
    public void Draw(in Camera cam, in RenderEnvironment env, double sunAngle01, GlTextureArray atlas,
        ushort sunLayer, ushort moonLayer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(atlas);

        _gl.Disable(GlConst.DepthTest);
        _gl.DepthMask(0);
        _gl.Disable(GlConst.CullFace);
        _gl.Disable(GlConst.Blend);

        Mat4 view = CameraMatrices.View(cam);
        Mat4 proj = CameraMatrices.Projection(cam);
        _gradient.Use();
        _gl.UniformMatrix4fv(_gradient.Uniform("uView"), 1, 0, (float*)&view);
        _gl.UniformMatrix4fv(_gradient.Uniform("uProj"), 1, 0, (float*)&proj);
        _gl.Uniform3f(_gradient.Uniform("uSky"), env.SkyR, env.SkyG, env.SkyB);
        _gl.BindVertexArray(_gradientVao);
        _gl.DrawArrays(GlConst.Triangles, 0, 6);

        if (cam.OrthoHeight > 0)
        {
            _gl.BindVertexArray(0);
            _gl.DepthMask(1);
            _gl.Enable(GlConst.DepthTest);
            _gl.Enable(GlConst.CullFace);
            return;
        }

        float* data = stackalloc float[BillboardVertices * FloatsPerVertex];
        double angle = sunAngle01 * (2.0 * Math.PI);
        float dx = (float)Math.Cos(angle);
        float dy = (float)Math.Sin(angle);
        WriteBillboard(data, dx, dy);
        WriteBillboard(data + 6 * FloatsPerVertex, -dx, -dy);

        _billboard.Use();
        _gl.UniformMatrix4fv(_billboard.Uniform("uView"), 1, 0, (float*)&view);
        _gl.UniformMatrix4fv(_billboard.Uniform("uProj"), 1, 0, (float*)&proj);
        _gl.Uniform1i(_billboard.Uniform("uAtlas"), 0);
        _gl.Uniform1f(_billboard.Uniform("uAlpha"), 1f);
        atlas.Bind(0);
        _gl.Enable(GlConst.Blend);
        _gl.BlendFunc(GlConst.SrcAlpha, GlConst.OneMinusSrcAlpha);

        _gl.BindVertexArray(_billboardVao);
        _gl.BindBuffer(GlConst.ArrayBuffer, _billboardVbo);
        _gl.BufferSubData(GlConst.ArrayBuffer, 0, BillboardVertices * FloatsPerVertex * sizeof(float), data);
        _gl.Uniform1f(_billboard.Uniform("uLayer"), sunLayer);
        _gl.DrawArrays(GlConst.Triangles, 0, 6);
        _gl.Uniform1f(_billboard.Uniform("uLayer"), moonLayer);
        _gl.DrawArrays(GlConst.Triangles, 6, 6);

        _gl.BindVertexArray(0);
        _gl.Disable(GlConst.Blend);
        _gl.DepthMask(1);
        _gl.Enable(GlConst.DepthTest);
        _gl.Enable(GlConst.CullFace);
    }

    /// <summary>Writes a camera-facing-origin quad centred at direction (dx, dy, 0) in the XY plane, 6 vertices.</summary>
    private static void WriteBillboard(float* o, float dx, float dy)
    {
        float cx = dx * Distance;
        float cy = dy * Distance;
        // Right axis is perpendicular to the direction inside the XY plane, up axis is +Z (the arc's normal).
        float rx = -dy * HalfSize;
        float ry = dx * HalfSize;
        float zz = HalfSize;
        Vertex(o, 0, cx - rx, cy - ry, -zz, 0f, 1f);
        Vertex(o, 1, cx + rx, cy + ry, -zz, 1f, 1f);
        Vertex(o, 2, cx + rx, cy + ry, zz, 1f, 0f);
        Vertex(o, 3, cx - rx, cy - ry, -zz, 0f, 1f);
        Vertex(o, 4, cx + rx, cy + ry, zz, 1f, 0f);
        Vertex(o, 5, cx - rx, cy - ry, zz, 0f, 0f);
    }

    private static void Vertex(float* o, int index, float x, float y, float z, float u, float v)
    {
        float* p = o + index * FloatsPerVertex;
        p[0] = x;
        p[1] = y;
        p[2] = z;
        p[3] = u;
        p[4] = v;
    }

    /// <summary>Releases GL resources.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gl.Unregister(this);
        uint v = _billboardVbo;
        uint a = _billboardVao;
        _gl.DeleteBuffers(1, &v);
        _gl.DeleteVertexArrays(1, &a);
        v = _gradientVbo;
        a = _gradientVao;
        _gl.DeleteBuffers(1, &v);
        _gl.DeleteVertexArrays(1, &a);
        _billboard.Dispose();
        _gradient.Dispose();
    }
}
