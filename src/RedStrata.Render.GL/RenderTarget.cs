using System;

namespace RedStrata.Render.GL;

/// <summary>
/// An off-screen framebuffer: an RGBA8 texture and a depth renderbuffer. The first row of the texture is the bottom of the
/// picture. Requires a current GL context.
/// </summary>
public sealed unsafe class RenderTarget : IDisposable, IGlResource
{
    private readonly GlApi _gl;
    private readonly int _requestedSamples;
    private int _samples;
    private int _maxSide;
    private readonly int[] _savedViewport = new int[4];
    private uint _texture;
    private uint _depth;
    private uint _framebuffer;

    // With multisampling the scene is drawn here and copied to the texture in End.
    private uint _sampledFramebuffer;
    private uint _sampledColor;
    private bool _savedScissor;
    private bool _active;
    private bool _disposed;

    public RenderTarget(GlApi gl)
        : this(gl, samples: 1)
    {
    }

    /// <summary>With more than one sample edges are smoothed. The driver may use fewer samples than asked for.</summary>
    internal RenderTarget(GlApi gl, int samples)
    {
        ArgumentNullException.ThrowIfNull(gl);
        _gl = gl;
        _requestedSamples = samples;
        ReadLimits();
        gl.Register(this);
    }

    /// <summary>GL name of the colour texture; 0 until <see cref="Resize"/> succeeds. It stays the same when the size changes; a context restore gives a new one.</summary>
    public uint TextureHandle => _texture;

    /// <summary>Width in pixels; 0 until <see cref="Resize"/> succeeds.</summary>
    public int Width { get; private set; }

    /// <summary>Height in pixels; 0 until <see cref="Resize"/> succeeds.</summary>
    public int Height { get; private set; }

    /// <summary>
    /// Allocates the buffers for this size. False means the size is not supported or the framebuffer is incomplete; the
    /// target is empty then. The content is undefined after a change of size.
    /// </summary>
    public bool Resize(int w, int h)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(w);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(h);
        if (_active)
        {
            throw new InvalidOperationException("Call End before Resize.");
        }

        if (w == Width && h == Height)
        {
            return true;
        }

        if (w > _maxSide || h > _maxSide)
        {
            Release();
            return false;
        }

        int drawBinding, readBinding, textureBinding, bufferBinding;
        _gl.GetIntegerv(GlConst.DrawFramebufferBinding, &drawBinding);
        _gl.GetIntegerv(GlConst.ReadFramebufferBinding, &readBinding);
        _gl.GetIntegerv(GlConst.TextureBinding2D, &textureBinding);
        _gl.GetIntegerv(GlConst.RenderbufferBinding, &bufferBinding);
        bool complete = Allocate(w, h);
        _gl.BindTexture(GlConst.Texture2D, (uint)textureBinding);
        _gl.BindRenderbuffer(GlConst.Renderbuffer, (uint)bufferBinding);
        _gl.BindFramebuffer(GlConst.DrawFramebuffer, (uint)drawBinding);
        _gl.BindFramebuffer(GlConst.ReadFramebuffer, (uint)readBinding);
        if (!complete)
        {
            Release();
            return false;
        }

        (Width, Height) = (w, h);
        return true;
    }

    /// <summary>
    /// Directs drawing into the target, with the GL viewport covering all of it and the scissor test off. The caller clears.
    /// </summary>
    public void Begin()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_active || Width == 0)
        {
            throw new InvalidOperationException(_active ? "Begin was called twice without End." : "Call Resize first.");
        }

        fixed (int* p = _savedViewport)
        {
            _gl.GetIntegerv(GlConst.ViewportRect, p);
        }

        _savedScissor = _gl.IsEnabled(GlConst.ScissorTest) != 0;
        _gl.Disable(GlConst.ScissorTest);
        _gl.BindFramebuffer(GlConst.Framebuffer, _samples > 1 ? _sampledFramebuffer : _framebuffer);
        _gl.Viewport(0, 0, Width, Height);
        _active = true;
    }

    /// <summary>Finishes the texture and restores framebuffer 0, the GL viewport and the scissor test.</summary>
    public void End()
    {
        if (!_active)
        {
            throw new InvalidOperationException("Call Begin before End.");
        }

        _active = false;
        _gl.Disable(GlConst.ScissorTest);
        if (_samples > 1)
        {
            _gl.BindFramebuffer(GlConst.ReadFramebuffer, _sampledFramebuffer);
            _gl.BindFramebuffer(GlConst.DrawFramebuffer, _framebuffer);
            _gl.BlitFramebuffer(0, 0, Width, Height, 0, 0, Width, Height, GlConst.ColorBufferBit, (uint)GlConst.Nearest);
        }

        DiscardScratch();
        _gl.BindFramebuffer(GlConst.Framebuffer, 0);
        _gl.Viewport(_savedViewport[0], _savedViewport[1], _savedViewport[2], _savedViewport[3]);
        if (_savedScissor)
        {
            _gl.Enable(GlConst.ScissorTest);
        }
    }

    /// <summary>Releases the GL objects.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _gl.Unregister(this);
            Release();
        }
    }

    void IGlResource.Forget()
    {
        _active = false;
        // The old names died with the old context, so they are forgotten, not deleted. The size stays for Create.
        _texture = _depth = _sampledColor = _framebuffer = _sampledFramebuffer = 0;
    }

    /// <summary>Allocates the buffers again at the same size. The content is undefined, as after a change of size.</summary>
    void IGlResource.Create(GlApi gl)
    {
        (int w, int h) = (Width, Height);
        Width = Height = 0;
        ReadLimits();
        if (w == 0 || w > _maxSide || h > _maxSide)
        {
            return;
        }

        bool complete = Allocate(w, h);
        _gl.BindTexture(GlConst.Texture2D, 0);
        _gl.BindRenderbuffer(GlConst.Renderbuffer, 0);
        _gl.BindFramebuffer(GlConst.Framebuffer, 0);
        if (complete)
        {
            (Width, Height) = (w, h);
        }
        else
        {
            Release();
        }
    }

    private void ReadLimits()
    {
        int maxTexture, maxBuffer, maxSamples;
        _gl.GetIntegerv(GlConst.MaxTextureSize, &maxTexture);
        _gl.GetIntegerv(GlConst.MaxRenderbufferSize, &maxBuffer);
        _gl.GetIntegerv(GlConst.MaxSamples, &maxSamples);
        _maxSide = Math.Min(maxTexture, maxBuffer);
        _samples = Math.Clamp(_requestedSamples, 1, Math.Max(1, maxSamples));
    }

    /// <summary>Tells a tile-based GPU that depth, and the multisampled colour already copied out, need not be written to memory.</summary>
    private void DiscardScratch()
    {
        if (!_gl.CanInvalidate)
        {
            return;
        }

        uint* attachments = stackalloc uint[2] { GlConst.DepthAttachment, GlConst.ColorAttachment0 };
        uint target = _samples > 1 ? GlConst.ReadFramebuffer : GlConst.Framebuffer;
        _gl.BindFramebuffer(target, _samples > 1 ? _sampledFramebuffer : _framebuffer);
        _gl.Invalidate(target, attachments, _samples > 1 ? 2 : 1);
    }

    private bool Allocate(int w, int h)
    {
        uint name;
        if (_texture == 0)
        {
            _gl.GenTextures(1, &name);
            _texture = name;
            _gl.GenRenderbuffers(1, &name);
            _depth = name;
            _gl.GenFramebuffers(1, &name);
            _framebuffer = name;
            if (_samples > 1)
            {
                _gl.GenRenderbuffers(1, &name);
                _sampledColor = name;
                _gl.GenFramebuffers(1, &name);
                _sampledFramebuffer = name;
            }
        }

        _gl.BindTexture(GlConst.Texture2D, _texture);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureMinFilter, GlConst.Linear);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureMagFilter, GlConst.Linear);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureWrapS, GlConst.ClampToEdge);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureWrapT, GlConst.ClampToEdge);
        _gl.TexImage2D(GlConst.Texture2D, 0, GlConst.Rgba8, w, h, 0, GlConst.Rgba, GlConst.UnsignedByte, null);

        // 0 means storage without multisampling; 1 may give a multisampled buffer that does not match the texture.
        int samples = _samples > 1 ? _samples : 0;
        _gl.BindRenderbuffer(GlConst.Renderbuffer, _depth);
        _gl.RenderbufferStorageMultisample(GlConst.Renderbuffer, samples, GlConst.DepthComponent24, w, h);

        _gl.BindFramebuffer(GlConst.Framebuffer, _framebuffer);
        _gl.FramebufferTexture2D(GlConst.Framebuffer, GlConst.ColorAttachment0, GlConst.Texture2D, _texture, 0);
        if (_samples == 1)
        {
            _gl.FramebufferRenderbuffer(GlConst.Framebuffer, GlConst.DepthAttachment, GlConst.Renderbuffer, _depth);
            return _gl.CheckFramebufferStatus(GlConst.Framebuffer) == GlConst.FramebufferComplete;
        }

        if (_gl.CheckFramebufferStatus(GlConst.Framebuffer) != GlConst.FramebufferComplete)
        {
            return false;
        }

        _gl.BindRenderbuffer(GlConst.Renderbuffer, _sampledColor);
        _gl.RenderbufferStorageMultisample(GlConst.Renderbuffer, samples, (uint)GlConst.Rgba8, w, h);
        _gl.BindFramebuffer(GlConst.Framebuffer, _sampledFramebuffer);
        _gl.FramebufferRenderbuffer(GlConst.Framebuffer, GlConst.ColorAttachment0, GlConst.Renderbuffer, _sampledColor);
        _gl.FramebufferRenderbuffer(GlConst.Framebuffer, GlConst.DepthAttachment, GlConst.Renderbuffer, _depth);
        return _gl.CheckFramebufferStatus(GlConst.Framebuffer) == GlConst.FramebufferComplete;
    }

    private void Release()
    {
        uint texture = _texture, depth = _depth, color = _sampledColor, first = _framebuffer, second = _sampledFramebuffer;
        _texture = _depth = _sampledColor = _framebuffer = _sampledFramebuffer = 0;
        Width = Height = 0;
        if (texture == 0)
        {
            return;
        }

        // GL ignores the name 0.
        _gl.DeleteFramebuffers(1, &first);
        _gl.DeleteFramebuffers(1, &second);
        _gl.DeleteRenderbuffers(1, &depth);
        _gl.DeleteRenderbuffers(1, &color);
        _gl.DeleteTextures(1, &texture);
    }
}
