using System;

namespace RedStrata.Render.GL;

public sealed unsafe partial class EntityRenderer : IGlResource
{
    private ShaderProgram _program = null!;
    private uint _vao;
    private uint _vbo;

    private void CreateGlResources()
    {
        _program = new ShaderProgram(_gl, EntityShaders.VertexSource, EntityShaders.FragmentSource);
        CreateBuffers();
        _gl.Register(this);
    }

    void IGlResource.Forget() => _vao = _vbo = 0; // The old names died with the old context.

    void IGlResource.Create(GlApi gl) => CreateBuffers();

    private void CreateBuffers()
    {
        uint vao;
        _gl.GenVertexArrays(1, &vao);
        _vao = vao;
        uint vbo;
        _gl.GenBuffers(1, &vbo);
        _vbo = vbo;

        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(GlConst.ArrayBuffer, _vbo);
        const int stride = FloatsPerVertex * sizeof(float);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 3, GlConst.Float, 0, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, GlConst.Float, 0, stride, (void*)12);
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 3, GlConst.Float, 0, stride, (void*)20);
        _gl.BindVertexArray(0);
    }

    /// <summary>Uploads the queued vertices and draws them with one call.</summary>
    public void End()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_active)
        {
            throw new InvalidOperationException("Call Begin before End.");
        }

        _active = false;
        if (_floatCount == 0 || _atlas is null)
        {
            return;
        }

        Mat4 view = CameraMatrices.View(_camera);
        Mat4 proj = CameraMatrices.Projection(_camera);
        _program.Use();
        _gl.UniformMatrix4fv(_program.Uniform("uView"), 1, 0, (float*)&view);
        _gl.UniformMatrix4fv(_program.Uniform("uProj"), 1, 0, (float*)&proj);
        _gl.Uniform3f(_program.Uniform("uSky"), _env.SkyR, _env.SkyG, _env.SkyB);
        _gl.Uniform1f(_program.Uniform("uFogStart"), _env.FogStart);
        _gl.Uniform1f(_program.Uniform("uFogEnd"), _env.FogEnd);
        CameraMatrices.Fog(_camera, _env.FogFromFocus, out float fogX, out float fogZ, out float fogScale, out float fogMode);
        _gl.Uniform4f(_program.Uniform("uFog"), fogX, fogZ, fogScale, fogMode);
        _gl.Uniform1f(_program.Uniform("uMinLight"), _env.MinLight);
        _gl.Uniform1i(_program.Uniform("uAtlas"), 0);
        _atlas.Bind(0);

        _gl.Enable(GlConst.DepthTest);
        _gl.DepthFunc(GlConst.Less);
        _gl.Disable(GlConst.CullFace);
        _gl.Disable(GlConst.Blend);

        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(GlConst.ArrayBuffer, _vbo);
        // New storage of the used size only: the driver does not stall on the previous frame's draw.
        fixed (float* p = _vertices)
        {
            _gl.BufferData(GlConst.ArrayBuffer, (nint)(_floatCount * sizeof(float)), p, GlConst.DynamicDraw);
        }

        _gl.DrawArrays(GlConst.Triangles, 0, _floatCount / FloatsPerVertex);
        _gl.BindVertexArray(0);
        _gl.Enable(GlConst.CullFace);
        _floatCount = 0;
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
        uint vbo = _vbo;
        uint vao = _vao;
        _gl.DeleteBuffers(1, &vbo);
        _gl.DeleteVertexArrays(1, &vao);
        _program.Dispose();
    }
}
