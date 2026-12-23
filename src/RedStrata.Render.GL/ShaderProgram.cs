using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Platform;

namespace RedStrata.Render.GL;

/// <summary>
/// A linked GLSL program with cached uniform locations. One shader body serves desktop 3.3 and OpenGL ES 3.0:
/// the constructor adds the <c>#version</c> header (and on ES the <c>highp</c> precision) for the context.
/// A source that already starts with <c>#version</c> is compiled as it is.
/// The program is built again after a context restore, so ask <see cref="Uniform"/> for locations instead of keeping them.
/// </summary>
public sealed unsafe class ShaderProgram : IDisposable, IGlResource
{
    private const string DesktopHeader = "#version 330 core\n";

    private const string EsHeader =
        "#version 300 es\n" +
        "precision highp float;\n" +
        "precision highp int;\n" +
        "precision highp sampler2D;\n" +
        "precision highp sampler2DArray;\n";

    private readonly GlApi _gl;
    private readonly string _vertexSource;
    private readonly string _fragmentSource;
    private readonly Dictionary<string, int> _uniforms = new();
    private bool _disposed;

    /// <summary>GL program name. It changes when the context is restored.</summary>
    public uint Handle { get; private set; }

    /// <summary>Compiles and links the vertex and fragment stages.</summary>
    /// <exception cref="InvalidOperationException">A stage or the link failed; the message holds the info log.</exception>
    public ShaderProgram(GlApi gl, string vertexSource, string fragmentSource)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentNullException.ThrowIfNull(vertexSource);
        ArgumentNullException.ThrowIfNull(fragmentSource);
        _gl = gl;
        _vertexSource = vertexSource;
        _fragmentSource = fragmentSource;
        Build();
        gl.Register(this);
    }

    /// <summary>Returns the uniform location for <paramref name="name"/>, caching the lookup.</summary>
    public int Uniform(string name)
    {
        if (_uniforms.TryGetValue(name, out int loc))
        {
            return loc;
        }
        byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            loc = _gl.GetUniformLocation(Handle, p);
        }
        _uniforms[name] = loc;
        return loc;
    }

    /// <summary>Makes this program current.</summary>
    public void Use() => _gl.UseProgram(Handle);

    /// <summary>Deletes the GL program.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _gl.Unregister(this);
        _gl.DeleteProgram(Handle);
    }

    void IGlResource.Forget()
    {
        _uniforms.Clear();
        Handle = 0;
    }

    void IGlResource.Create(GlApi gl)
    {
        Build();
    }

    /// <summary>The text handed to the compiler for one stage.</summary>
    internal static string WithHeader(GraphicsProfile profile, string source)
    {
        if (source.StartsWith("#version", StringComparison.Ordinal))
        {
            return source;
        }
        return (profile == GraphicsProfile.Es30 ? EsHeader : DesktopHeader) + source;
    }

    private void Build()
    {
        uint vs = Compile(_gl, GlConst.VertexShader, WithHeader(_gl.Profile, _vertexSource));
        uint fs = 0;
        uint program = 0;
        try
        {
            fs = Compile(_gl, GlConst.FragmentShader, WithHeader(_gl.Profile, _fragmentSource));
            program = _gl.CreateProgram();
            _gl.AttachShader(program, vs);
            _gl.AttachShader(program, fs);
            _gl.LinkProgram(program);
            int ok = 0;
            _gl.GetProgramiv(program, GlConst.LinkStatus, &ok);
            if (ok == 0)
            {
                string log = ReadProgramLog(_gl, program);
                _gl.DeleteProgram(program);
                throw new ShaderBuildException(log, linking: true);
            }
            Handle = program;
        }
        finally
        {
            _gl.DeleteShader(vs);
            if (fs != 0)
            {
                _gl.DeleteShader(fs);
            }
        }
    }

    private static uint Compile(GlApi gl, uint type, string source)
    {
        uint shader = gl.CreateShader(type);
        byte[] bytes = Encoding.ASCII.GetBytes(source);
        fixed (byte* src = bytes)
        {
            byte* ptr = src;
            int len = bytes.Length;
            gl.ShaderSource(shader, 1, &ptr, &len);
        }
        gl.CompileShader(shader);
        int ok = 0;
        gl.GetShaderiv(shader, GlConst.CompileStatus, &ok);
        if (ok == 0)
        {
            string log = ReadShaderLog(gl, shader);
            gl.DeleteShader(shader);
            throw new ShaderBuildException(log, linking: false);
        }
        return shader;
    }

    private static string ReadShaderLog(GlApi gl, uint shader)
    {
        byte[] buf = new byte[4096];
        int written = 0;
        fixed (byte* p = buf)
        {
            gl.GetShaderInfoLog(shader, buf.Length, &written, p);
        }
        return Encoding.ASCII.GetString(buf, 0, written);
    }

    private static string ReadProgramLog(GlApi gl, uint program)
    {
        byte[] buf = new byte[4096];
        int written = 0;
        fixed (byte* p = buf)
        {
            gl.GetProgramInfoLog(program, buf.Length, &written, p);
        }
        return Encoding.ASCII.GetString(buf, 0, written);
    }
}
