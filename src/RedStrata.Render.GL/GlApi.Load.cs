using System;
using System.Runtime.InteropServices;
using RedStrata.Platform;

namespace RedStrata.Render.GL;

public sealed unsafe partial class GlApi
{
    /// <summary>
    /// Resolves every entry point used by the renderers; all of them exist in OpenGL 3.3 core and in OpenGL ES 3.0. The context must be
    /// current, now and in <see cref="RestoreResources"/>.
    /// </summary>
    /// <param name="loader">Returns the address of a GL function by name, or zero if absent.</param>
    /// <exception cref="ArgumentNullException">The loader is null.</exception>
    /// <exception cref="InvalidOperationException">A required function was not found; the message names it.</exception>
    public GlApi(Func<string, nint> loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        _loader = loader;
        Load();
    }

    private void Load()
    {
        Func<string, nint> loader = _loader;
        GenBuffers = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glGenBuffers");
        DeleteBuffers = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glDeleteBuffers");
        BindBuffer = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glBindBuffer");
        BufferData = (delegate* unmanaged<uint, nint, void*, uint, void>)Resolve(loader, "glBufferData");
        BufferSubData = (delegate* unmanaged<uint, nint, nint, void*, void>)Resolve(loader, "glBufferSubData");
        GenVertexArrays = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glGenVertexArrays");
        DeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glDeleteVertexArrays");
        BindVertexArray = (delegate* unmanaged<uint, void>)Resolve(loader, "glBindVertexArray");
        EnableVertexAttribArray = (delegate* unmanaged<uint, void>)Resolve(loader, "glEnableVertexAttribArray");
        VertexAttribPointer = (delegate* unmanaged<uint, int, uint, byte, int, void*, void>)Resolve(loader, "glVertexAttribPointer");
        VertexAttribIPointer = (delegate* unmanaged<uint, int, uint, int, void*, void>)Resolve(loader, "glVertexAttribIPointer");
        CreateShader = (delegate* unmanaged<uint, uint>)Resolve(loader, "glCreateShader");
        ShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)Resolve(loader, "glShaderSource");
        CompileShader = (delegate* unmanaged<uint, void>)Resolve(loader, "glCompileShader");
        GetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)Resolve(loader, "glGetShaderiv");
        GetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Resolve(loader, "glGetShaderInfoLog");
        DeleteShader = (delegate* unmanaged<uint, void>)Resolve(loader, "glDeleteShader");
        CreateProgram = (delegate* unmanaged<uint>)Resolve(loader, "glCreateProgram");
        AttachShader = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glAttachShader");
        LinkProgram = (delegate* unmanaged<uint, void>)Resolve(loader, "glLinkProgram");
        GetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)Resolve(loader, "glGetProgramiv");
        GetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)Resolve(loader, "glGetProgramInfoLog");
        DeleteProgram = (delegate* unmanaged<uint, void>)Resolve(loader, "glDeleteProgram");
        UseProgram = (delegate* unmanaged<uint, void>)Resolve(loader, "glUseProgram");
        GetUniformLocation = (delegate* unmanaged<uint, byte*, int>)Resolve(loader, "glGetUniformLocation");
        Uniform1i = (delegate* unmanaged<int, int, void>)Resolve(loader, "glUniform1i");
        Uniform1f = (delegate* unmanaged<int, float, void>)Resolve(loader, "glUniform1f");
        Uniform2f = (delegate* unmanaged<int, float, float, void>)Resolve(loader, "glUniform2f");
        GetActiveUniform = (delegate* unmanaged<uint, uint, int, int*, int*, uint*, byte*, void>)Resolve(loader, "glGetActiveUniform");
        Uniform3f = (delegate* unmanaged<int, float, float, float, void>)Resolve(loader, "glUniform3f");
        Uniform4f = (delegate* unmanaged<int, float, float, float, float, void>)Resolve(loader, "glUniform4f");
        UniformMatrix4fv = (delegate* unmanaged<int, int, byte, float*, void>)Resolve(loader, "glUniformMatrix4fv");
        DrawElements = (delegate* unmanaged<uint, int, uint, void*, void>)Resolve(loader, "glDrawElements");
        DrawArrays = (delegate* unmanaged<uint, int, int, void>)Resolve(loader, "glDrawArrays");
        DrawElementsInstanced = (delegate* unmanaged<uint, int, uint, void*, int, void>)Resolve(loader, "glDrawElementsInstanced");
        VertexAttribDivisor = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glVertexAttribDivisor");
        Enable = (delegate* unmanaged<uint, void>)Resolve(loader, "glEnable");
        Disable = (delegate* unmanaged<uint, void>)Resolve(loader, "glDisable");
        BlendFunc = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glBlendFunc");
        DepthMask = (delegate* unmanaged<byte, void>)Resolve(loader, "glDepthMask");
        DepthFunc = (delegate* unmanaged<uint, void>)Resolve(loader, "glDepthFunc");
        CullFace = (delegate* unmanaged<uint, void>)Resolve(loader, "glCullFace");
        Viewport = (delegate* unmanaged<int, int, int, int, void>)Resolve(loader, "glViewport");
        Clear = (delegate* unmanaged<uint, void>)Resolve(loader, "glClear");
        ClearColor = (delegate* unmanaged<float, float, float, float, void>)Resolve(loader, "glClearColor");
        GetError = (delegate* unmanaged<uint>)Resolve(loader, "glGetError");
        GetString = (delegate* unmanaged<uint, byte*>)Resolve(loader, "glGetString");
        TexImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)Resolve(loader, "glTexImage2D");
        TexSubImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)Resolve(loader, "glTexSubImage2D");
        GenTextures = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glGenTextures");
        DeleteTextures = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glDeleteTextures");
        BindTexture = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glBindTexture");
        TexParameteri = (delegate* unmanaged<uint, uint, int, void>)Resolve(loader, "glTexParameteri");
        PixelStorei = (delegate* unmanaged<uint, int, void>)Resolve(loader, "glPixelStorei");
        ActiveTexture = (delegate* unmanaged<uint, void>)Resolve(loader, "glActiveTexture");
        TexImage3D = (delegate* unmanaged<uint, int, int, int, int, int, int, uint, uint, void*, void>)Resolve(loader, "glTexImage3D");
        TexSubImage3D = (delegate* unmanaged<uint, int, int, int, int, int, int, int, uint, uint, void*, void>)Resolve(loader, "glTexSubImage3D");
        GenerateMipmap = (delegate* unmanaged<uint, void>)Resolve(loader, "glGenerateMipmap");
        Uniform3fv = (delegate* unmanaged<int, int, float*, void>)Resolve(loader, "glUniform3fv");
        PolygonOffset = (delegate* unmanaged<float, float, void>)Resolve(loader, "glPolygonOffset");
        GenFramebuffers = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glGenFramebuffers");
        DeleteFramebuffers = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glDeleteFramebuffers");
        BindFramebuffer = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glBindFramebuffer");
        FramebufferTexture2D = (delegate* unmanaged<uint, uint, uint, uint, int, void>)Resolve(loader, "glFramebufferTexture2D");
        FramebufferRenderbuffer = (delegate* unmanaged<uint, uint, uint, uint, void>)Resolve(loader, "glFramebufferRenderbuffer");
        CheckFramebufferStatus = (delegate* unmanaged<uint, uint>)Resolve(loader, "glCheckFramebufferStatus");
        BlitFramebuffer = (delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void>)Resolve(loader, "glBlitFramebuffer");
        GenRenderbuffers = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glGenRenderbuffers");
        DeleteRenderbuffers = (delegate* unmanaged<int, uint*, void>)Resolve(loader, "glDeleteRenderbuffers");
        BindRenderbuffer = (delegate* unmanaged<uint, uint, void>)Resolve(loader, "glBindRenderbuffer");
        RenderbufferStorageMultisample = (delegate* unmanaged<uint, int, uint, int, int, void>)Resolve(loader, "glRenderbufferStorageMultisample");
        GetIntegerv = (delegate* unmanaged<uint, int*, void>)Resolve(loader, "glGetIntegerv");
        IsEnabled = (delegate* unmanaged<uint, byte>)Resolve(loader, "glIsEnabled");
        ReadPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)Resolve(loader, "glReadPixels");

        Profile = Text(GetString(GlVersion)).Contains("OpenGL ES", StringComparison.Ordinal) ? GraphicsProfile.Es30 : GraphicsProfile.Desktop33;
        // Optional: only a saving on tile-based GPUs, so only asked for on ES.
        InvalidateFramebuffer = Profile == GraphicsProfile.Es30
            ? (delegate* unmanaged<uint, int, uint*, void>)loader("glInvalidateFramebuffer")
            : null;
        RendererName = Text(GetString(GlRenderer));
        int layers = 0;
        GetIntegerv(GlMaxArrayTextureLayers, &layers);
        MaxTextureLayers = Math.Max(layers, MinTextureLayers);
    }

    private static string Text(byte* text) => text == null ? "" : Marshal.PtrToStringUTF8((nint)text) ?? "";

    private static void* Resolve(Func<string, nint> loader, string name)
    {
        nint address = loader(name);
        if (address == 0)
        {
            throw new InvalidOperationException("OpenGL function not available: " + name);
        }
        return (void*)address;
    }
}
