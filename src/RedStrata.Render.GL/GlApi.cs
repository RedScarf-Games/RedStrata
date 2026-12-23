using System;
using System.Collections.Generic;
using RedStrata.Platform;

namespace RedStrata.Render.GL;

/// <summary>
/// OpenGL 3.3 core or OpenGL ES 3.0 entry points resolved at construction through a loader such as
/// <c>IGameWindow.GetProcAddress</c>. Each field is a native function pointer using the
/// platform default calling convention (Windows x64, Linux x64, Android arm64).
/// Constructor and loading live in GlApi.Load.cs.
/// </summary>
public sealed unsafe partial class GlApi
{
    private const uint GlRenderer = 0x1F01, GlVersion = 0x1F02, GlMaxArrayTextureLayers = 0x88FF;

    /// <summary>Every OpenGL 3.3 and ES 3.0 driver supports at least this many.</summary>
    private const uint GlWindowDepth = 0x1801, GlWindowStencil = 0x1802;
    private const int MinTextureLayers = 256;

    private readonly Func<string, nint> _loader;
    private readonly List<IGlResource> _resources = new();
    private bool _restoring;

    /// <summary>What the current context is.</summary>
    public GraphicsProfile Profile { get; private set; }

    /// <summary>Name of the graphics card or its driver, for logs and crash reports.</summary>
    public string RendererName { get; private set; } = "";

    /// <summary>Largest number of layers in a texture array, at least 256.</summary>
    public int MaxTextureLayers { get; private set; }

    /// <summary>Number of times the context was replaced. When it has changed, object names made before are gone.</summary>
    public int ContextGeneration { get; private set; }

    /// <summary>
    /// Call it after the context was lost and a new one is current (<c>GameApp</c> does). Calls <see cref="IGlResource.Forget"/> on every
    /// registered object, then <see cref="IGlResource.Create"/> on every one, in the order of registration. An exception leaves them unusable.
    /// </summary>
    public void RestoreResources()
    {
        ThrowIfRestoring();
        ContextGeneration++;
        Load(); // Function addresses may belong to a context.
        _restoring = true;
        try
        {
            foreach (IGlResource resource in _resources)
            {
                resource.Forget();
            }

            foreach (IGlResource resource in _resources)
            {
                resource.Create(this);
            }
        }
        finally
        {
            _restoring = false;
        }
    }

    /// <summary>Adds an object that <see cref="RestoreResources"/> rebuilds, after those added before. See <see cref="IGlResource"/>.</summary>
    /// <exception cref="InvalidOperationException">The object is already registered, or a restore is running.</exception>
    public void Register(IGlResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ThrowIfRestoring();
        if (_resources.Contains(resource))
        {
            throw new InvalidOperationException("The object is already registered.");
        }

        _resources.Add(resource);
    }

    /// <summary>For the disposal of the object. Does nothing if it is not registered.</summary>
    /// <exception cref="InvalidOperationException">A restore is running.</exception>
    public void Unregister(IGlResource resource)
    {
        ThrowIfRestoring();
        // Objects mostly go in reverse order.
        int index = _resources.LastIndexOf(resource);
        if (index >= 0)
        {
            _resources.RemoveAt(index);
        }
    }

    private void ThrowIfRestoring()
    {
        if (_restoring)
        {
            throw new InvalidOperationException("Not allowed while the graphics objects are being restored.");
        }
    }

    /// <summary>glGenBuffers.</summary>
    internal delegate* unmanaged<int, uint*, void> GenBuffers;
    /// <summary>glDeleteBuffers.</summary>
    internal delegate* unmanaged<int, uint*, void> DeleteBuffers;
    /// <summary>glBindBuffer.</summary>
    internal delegate* unmanaged<uint, uint, void> BindBuffer;
    /// <summary>glBufferData.</summary>
    internal delegate* unmanaged<uint, nint, void*, uint, void> BufferData;
    /// <summary>glBufferSubData.</summary>
    internal delegate* unmanaged<uint, nint, nint, void*, void> BufferSubData;
    /// <summary>glGenVertexArrays.</summary>
    internal delegate* unmanaged<int, uint*, void> GenVertexArrays;
    /// <summary>glDeleteVertexArrays.</summary>
    internal delegate* unmanaged<int, uint*, void> DeleteVertexArrays;
    /// <summary>glBindVertexArray.</summary>
    internal delegate* unmanaged<uint, void> BindVertexArray;
    /// <summary>glEnableVertexAttribArray.</summary>
    internal delegate* unmanaged<uint, void> EnableVertexAttribArray;
    /// <summary>glVertexAttribPointer.</summary>
    internal delegate* unmanaged<uint, int, uint, byte, int, void*, void> VertexAttribPointer;
    /// <summary>glVertexAttribIPointer.</summary>
    internal delegate* unmanaged<uint, int, uint, int, void*, void> VertexAttribIPointer;
    /// <summary>glCreateShader.</summary>
    internal delegate* unmanaged<uint, uint> CreateShader;
    /// <summary>glShaderSource.</summary>
    internal delegate* unmanaged<uint, int, byte**, int*, void> ShaderSource;
    /// <summary>glCompileShader.</summary>
    internal delegate* unmanaged<uint, void> CompileShader;
    /// <summary>glGetShaderiv.</summary>
    internal delegate* unmanaged<uint, uint, int*, void> GetShaderiv;
    /// <summary>glGetShaderInfoLog.</summary>
    internal delegate* unmanaged<uint, int, int*, byte*, void> GetShaderInfoLog;
    /// <summary>glDeleteShader.</summary>
    internal delegate* unmanaged<uint, void> DeleteShader;
    /// <summary>glCreateProgram.</summary>
    internal delegate* unmanaged<uint> CreateProgram;
    /// <summary>glAttachShader.</summary>
    internal delegate* unmanaged<uint, uint, void> AttachShader;
    /// <summary>glLinkProgram.</summary>
    internal delegate* unmanaged<uint, void> LinkProgram;
    /// <summary>glGetProgramiv.</summary>
    internal delegate* unmanaged<uint, uint, int*, void> GetProgramiv;
    /// <summary>glGetProgramInfoLog.</summary>
    internal delegate* unmanaged<uint, int, int*, byte*, void> GetProgramInfoLog;
    /// <summary>glDeleteProgram.</summary>
    internal delegate* unmanaged<uint, void> DeleteProgram;
    /// <summary>glUseProgram.</summary>
    internal delegate* unmanaged<uint, void> UseProgram;
    /// <summary>glGetUniformLocation.</summary>
    internal delegate* unmanaged<uint, byte*, int> GetUniformLocation;
    /// <summary>glUniform1i.</summary>
    internal delegate* unmanaged<int, int, void> Uniform1i;
    /// <summary>glUniform1f.</summary>
    internal delegate* unmanaged<int, float, void> Uniform1f;
    /// <summary>glUniform2f.</summary>
    internal delegate* unmanaged<int, float, float, void> Uniform2f;
    /// <summary>glGetActiveUniform.</summary>
    internal delegate* unmanaged<uint, uint, int, int*, int*, uint*, byte*, void> GetActiveUniform;
    /// <summary>glUniform3f.</summary>
    internal delegate* unmanaged<int, float, float, float, void> Uniform3f;
    /// <summary>glUniform4f.</summary>
    internal delegate* unmanaged<int, float, float, float, float, void> Uniform4f;
    /// <summary>glUniformMatrix4fv.</summary>
    internal delegate* unmanaged<int, int, byte, float*, void> UniformMatrix4fv;
    /// <summary>glDrawElements.</summary>
    internal delegate* unmanaged<uint, int, uint, void*, void> DrawElements;
    /// <summary>glDrawArrays.</summary>
    internal delegate* unmanaged<uint, int, int, void> DrawArrays;
    /// <summary>glEnable.</summary>
    internal delegate* unmanaged<uint, void> Enable;
    /// <summary>glDisable.</summary>
    internal delegate* unmanaged<uint, void> Disable;
    /// <summary>glBlendFunc.</summary>
    internal delegate* unmanaged<uint, uint, void> BlendFunc;
    /// <summary>glDepthMask.</summary>
    internal delegate* unmanaged<byte, void> DepthMask;
    /// <summary>glDepthFunc.</summary>
    internal delegate* unmanaged<uint, void> DepthFunc;
    /// <summary>glCullFace.</summary>
    internal delegate* unmanaged<uint, void> CullFace;
    /// <summary>glViewport.</summary>
    internal delegate* unmanaged<int, int, int, int, void> Viewport;
    /// <summary>glClear.</summary>
    internal delegate* unmanaged<uint, void> Clear;
    /// <summary>glClearColor.</summary>
    internal delegate* unmanaged<float, float, float, float, void> ClearColor;
    /// <summary>glGetError.</summary>
    internal delegate* unmanaged<uint> GetError;
    /// <summary>glGetString.</summary>
    internal delegate* unmanaged<uint, byte*> GetString;
    /// <summary>glTexSubImage2D.</summary>
    internal delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> TexSubImage2D;
    /// <summary>glTexImage2D.</summary>
    internal delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> TexImage2D;
    /// <summary>glGenTextures.</summary>
    internal delegate* unmanaged<int, uint*, void> GenTextures;
    /// <summary>glDeleteTextures.</summary>
    internal delegate* unmanaged<int, uint*, void> DeleteTextures;
    /// <summary>glBindTexture.</summary>
    internal delegate* unmanaged<uint, uint, void> BindTexture;
    /// <summary>glTexParameteri.</summary>
    internal delegate* unmanaged<uint, uint, int, void> TexParameteri;
    /// <summary>A <see cref="FarPass"/> is open: surface materials see it as s.farLand.</summary>
    internal bool InFarPass { get; set; }

    /// <summary>glPixelStorei.</summary>
    internal delegate* unmanaged<uint, int, void> PixelStorei;
    /// <summary>glActiveTexture.</summary>
    internal delegate* unmanaged<uint, void> ActiveTexture;
    /// <summary>glTexImage3D.</summary>
    internal delegate* unmanaged<uint, int, int, int, int, int, int, uint, uint, void*, void> TexImage3D;
    /// <summary>glTexSubImage3D.</summary>
    internal delegate* unmanaged<uint, int, int, int, int, int, int, int, uint, uint, void*, void> TexSubImage3D;
    /// <summary>glGenerateMipmap.</summary>
    internal delegate* unmanaged<uint, void> GenerateMipmap;
    /// <summary>glUniform3fv.</summary>
    internal delegate* unmanaged<int, int, float*, void> Uniform3fv;
    /// <summary>glPolygonOffset.</summary>
    internal delegate* unmanaged<float, float, void> PolygonOffset;
    /// <summary>glGenFramebuffers.</summary>
    internal delegate* unmanaged<int, uint*, void> GenFramebuffers;
    /// <summary>glDeleteFramebuffers.</summary>
    internal delegate* unmanaged<int, uint*, void> DeleteFramebuffers;
    /// <summary>glBindFramebuffer.</summary>
    internal delegate* unmanaged<uint, uint, void> BindFramebuffer;
    /// <summary>glFramebufferTexture2D.</summary>
    internal delegate* unmanaged<uint, uint, uint, uint, int, void> FramebufferTexture2D;
    /// <summary>glFramebufferRenderbuffer.</summary>
    internal delegate* unmanaged<uint, uint, uint, uint, void> FramebufferRenderbuffer;
    /// <summary>glCheckFramebufferStatus.</summary>
    internal delegate* unmanaged<uint, uint> CheckFramebufferStatus;
    /// <summary>glBlitFramebuffer.</summary>
    internal delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void> BlitFramebuffer;
    /// <summary>glGenRenderbuffers.</summary>
    internal delegate* unmanaged<int, uint*, void> GenRenderbuffers;
    /// <summary>glDeleteRenderbuffers.</summary>
    internal delegate* unmanaged<int, uint*, void> DeleteRenderbuffers;
    /// <summary>glBindRenderbuffer.</summary>
    internal delegate* unmanaged<uint, uint, void> BindRenderbuffer;
    /// <summary>glRenderbufferStorageMultisample.</summary>
    internal delegate* unmanaged<uint, int, uint, int, int, void> RenderbufferStorageMultisample;
    /// <summary>glGetIntegerv.</summary>
    internal delegate* unmanaged<uint, int*, void> GetIntegerv;
    /// <summary>glIsEnabled.</summary>
    internal delegate* unmanaged<uint, byte> IsEnabled;
    /// <summary>glReadPixels.</summary>
    internal delegate* unmanaged<int, int, int, int, uint, uint, void*, void> ReadPixels;
    /// <summary>glInvalidateFramebuffer; null on desktop and where the driver lacks it.</summary>
    internal delegate* unmanaged<uint, int, uint*, void> InvalidateFramebuffer;

    internal bool CanInvalidate => InvalidateFramebuffer != null;

    internal void Invalidate(uint target, uint* attachments, int count) => InvalidateFramebuffer(target, count, attachments);

    /// <summary>
    /// Drops the depth (and stencil) content of the framebuffer drawn to, so that a tile-based GPU does not write it to memory.
    /// Call it after the last draw of a frame, before the buffers are swapped. Does nothing on desktop OpenGL.
    /// </summary>
    public void InvalidateDepth()
    {
        if (!CanInvalidate)
        {
            return;
        }

        int framebuffer = 0;
        GetIntegerv(GlConst.DrawFramebufferBinding, &framebuffer);
        // The window's own framebuffer names its buffers differently from a framebuffer object.
        uint* attachments = stackalloc uint[2] { GlWindowDepth, GlWindowStencil };
        if (framebuffer != 0)
        {
            attachments[0] = GlConst.DepthAttachment;
        }

        Invalidate(GlConst.Framebuffer, attachments, framebuffer == 0 ? 2 : 1);
    }
    /// <summary>glDrawElementsInstanced.</summary>
    internal delegate* unmanaged<uint, int, uint, void*, int, void> DrawElementsInstanced;
    /// <summary>glVertexAttribDivisor.</summary>
    internal delegate* unmanaged<uint, uint, void> VertexAttribDivisor;
}
