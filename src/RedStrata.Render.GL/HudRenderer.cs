using System;

namespace RedStrata.Render.GL;

/// <summary>
/// Batched 2D HUD renderer: solid rectangles, sprites, text and a crosshair, in pixel
/// coordinates with the origin at the top-left. Call Begin, draw, then End once per frame.
/// </summary>
public sealed unsafe partial class HudRenderer : IDisposable, IGlResource
{
    private const int CrosshairArm = 10;
    private const int CrosshairThickness = 2;

    private readonly GlApi _gl;
    private float[] _batch = new float[HudVertices.FloatsPerQuad * 64];
    private GlTextureArray? _sprites;
    private int _count;
    private int _width;
    private int _height;
    private bool _clipped;
    private float _clipLeft;
    private float _clipTop;
    private float _clipRight;
    private float _clipBottom;
    private bool _disposed;

    /// <summary>Creates the HUD renderer and its GL resources. Requires a current GL context.</summary>
    public HudRenderer(GlApi gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _program = new ShaderProgram(_gl, VertexSource, FragmentSource); // First: if it fails, nothing else exists yet.
        CreateBuffersAndAtlas();
        _gl.Register(this); // After the program, so that it is restored first.
    }

    /// <summary>Starts a HUD batch for a viewport of the given pixel size.</summary>
    public void Begin(int width, int height)
    {
        ThrowIfDisposed();
        _width = width;
        _height = height;
        _count = 0;
        _clipped = false;
    }

    /// <summary>Appends a solid colour rectangle in pixel coordinates.</summary>
    public void DrawRect(float x, float y, float w, float h, float r, float g, float b, float a)
    {
        ThrowIfDisposed();
        Append(x, y, w, h, -1f, -1f, -1f, -1f, r, g, b, a);
    }

    /// <summary>Appends text using the 8x8 font scaled by <paramref name="scale"/>. '\n' starts a new line.</summary>
    public void DrawText(string text, float x, float y, float scale, float r, float g, float b, float a)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(text);
        float cx = x;
        float cy = y;
        float size = 8f * scale;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n')
            {
                cx = x;
                cy += size;
                continue;
            }

            if (c != ' ')
            {
                HudVertices.GlyphUv(c, out float u0, out float v0, out float u1, out float v1);
                Append(cx, cy, size, size, u0, v0, u1, v1, r, g, b, a);
            }

            cx += size;
        }
    }

    /// <summary>Measures text in pixels: widest line by total line count, scaled by <paramref name="scale"/>.</summary>
    public static (float W, float H) MeasureText(string text, float scale)
    {
        ArgumentNullException.ThrowIfNull(text);
        int lines = 1;
        int maxChars = 0;
        int lineChars = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines++;
                lineChars = 0;
            }
            else
            {
                lineChars++;
                if (lineChars > maxChars)
                {
                    maxChars = lineChars;
                }
            }
        }

        return (maxChars * 8f * scale, lines * 8f * scale);
    }

    /// <summary>Appends a centred white crosshair with a dark outline.</summary>
    public void DrawCrosshair()
    {
        ThrowIfDisposed();
        float cx = _width * 0.5f;
        float cy = _height * 0.5f;
        float arm = CrosshairArm * 2f;
        float t = CrosshairThickness;
        const float o = 1f;
        DrawRect(cx - CrosshairArm - o, cy - t * 0.5f - o, arm + o * 2f, t + o * 2f, 0f, 0f, 0f, 1f);
        DrawRect(cx - t * 0.5f - o, cy - CrosshairArm - o, t + o * 2f, arm + o * 2f, 0f, 0f, 0f, 1f);
        DrawRect(cx - CrosshairArm, cy - t * 0.5f, arm, t, 1f, 1f, 1f, 1f);
        DrawRect(cx - t * 0.5f, cy - CrosshairArm, t, arm, 1f, 1f, 1f, 1f);
    }

    /// <summary>Uploads the batch and issues one draw call with blending on and depth test off.</summary>
    public void End()
    {
        ThrowIfDisposed();
        Flush();
    }

    /// <summary>Draws what the batch has so far.</summary>
    private void Flush()
    {
        if (_count == 0)
        {
            return;
        }

        _gl.Disable(GlConst.DepthTest);
        _gl.Disable(GlConst.CullFace);
        _gl.Enable(GlConst.Blend);
        _gl.BlendFunc(SrcAlpha, OneMinusSrcAlpha);

        _program.Use();

        // Column-major orthographic matrix mapping pixel space (origin top-left) to clip space.
        float* proj = stackalloc float[16];
        new Span<float>(proj, 16).Clear();
        proj[0] = 2f / Math.Max(_width, 1);
        proj[5] = -2f / Math.Max(_height, 1);
        proj[10] = 1f;
        proj[12] = -1f;
        proj[13] = 1f;
        proj[15] = 1f;
        _gl.UniformMatrix4fv(_program.Uniform("proj"), 1, 0, proj);
        _gl.Uniform1i(_program.Uniform("atlas"), 0);
        _gl.Uniform1i(_program.Uniform("sprites"), 1);
        _gl.Uniform1i(_program.Uniform("glyphs"), 2);
        if (_sprites is not null)
        {
            _sprites.Bind(1);
        }
        if (_glyphTexture != 0)
        {
            _gl.ActiveTexture(GlConst.Texture0 + 2);
            _gl.BindTexture(GlConst.Texture2D, _glyphTexture);
        }
        _gl.ActiveTexture(GlConst.Texture0);
        _gl.BindTexture(GlConst.Texture2D, _atlas);
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(GlConst.ArrayBuffer, _vbo);
        fixed (float* p = _batch)
        {
            _gl.BufferData(GlConst.ArrayBuffer, (nint)(_count * sizeof(float)), p, GlConst.StreamDraw);
        }

        _gl.DrawArrays(GlConst.Triangles, 0, _count / HudVertices.FloatsPerVertex);

        _gl.Disable(GlConst.Blend);
        _gl.Enable(GlConst.DepthTest);
        _count = 0;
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
        uint atlas = _atlas;
        uint glyphs = _glyphTexture;
        _gl.DeleteBuffers(1, &vbo);
        _gl.DeleteVertexArrays(1, &vao);
        _gl.DeleteTextures(1, &atlas);
        _gl.DeleteTextures(1, &glyphs); // 0 is ignored.
        _program.Dispose();
    }

    void IGlResource.Forget() => _count = 0; // A batch in progress is dropped.

    /// <summary>Builds the GL objects again. Glyphs are rasterised again on use.</summary>
    void IGlResource.Create(GlApi gl)
    {
        CreateBuffersAndAtlas();
        if (_glyphTexture != 0)
        {
            _glyphTexture = CreateAlphaTexture(SmoothFont.AtlasSize, SmoothFont.AtlasSize, null);
            _smooth?.Restart();
        }
    }

    /// <summary>Sets the sprite atlas (texture array) used by <see cref="DrawSprite"/> and <see cref="DrawNineSlice"/>. Null reverts to flat colour quads.</summary>
    public void SetSprites(GlTextureArray? atlas)
    {
        ThrowIfDisposed();
        _sprites = atlas;
    }

    /// <summary>Appends a sprite from the sprite atlas layer, tinted by the colour. Without an atlas it draws a flat colour quad.</summary>
    public void DrawSprite(int layer, float x, float y, float w, float h, float r, float g, float b, float a)
    {
        ThrowIfDisposed();
        if (_sprites is null || layer < 0)
        {
            Append(x, y, w, h, -1f, -1f, -1f, -1f, r, g, b, a);
            return;
        }

        Append(x, y, w, h, 0f, 0f, 1f, 1f, r, g, b, a, layer);
    }

    /// <summary>
    /// Appends a nine-slice sprite: corners keep <paramref name="border"/> screen pixels, edges and centre stretch.
    /// The source border is fixed at 4/16 of the texture.
    /// </summary>
    public void DrawNineSlice(int layer, float x, float y, float w, float h, float border,
        float r, float g, float b, float a)
    {
        ThrowIfDisposed();
        if (_sprites is null || layer < 0)
        {
            Append(x, y, w, h, -1f, -1f, -1f, -1f, r, g, b, a);
            return;
        }

        Reserve(HudVertices.FloatsPerNineSlice);
        Keep(HudVertices.AppendNineSlice(_batch.AsSpan(_count), layer, x, y, w, h, border, r, g, b, a));
    }

    /// <summary>
    /// Everything drawn until <see cref="ClearClip"/>, the next <see cref="SetClip"/> or <see cref="Begin"/> is cut to a rectangle, in pixels.
    /// </summary>
    public void SetClip(float x, float y, float w, float h)
    {
        ThrowIfDisposed();
        _clipped = true;
        _clipLeft = x;
        _clipTop = y;
        _clipRight = x + w;
        _clipBottom = y + h;
    }

    /// <summary>Ends <see cref="SetClip"/>.</summary>
    public void ClearClip()
    {
        ThrowIfDisposed();
        _clipped = false;
    }

    private void Append(float x, float y, float w, float h, float u0, float v0, float u1, float v1,
        float r, float g, float b, float a, float layer = -1f)
    {
        Reserve(HudVertices.FloatsPerQuad);
        Keep(HudVertices.AppendQuad(_batch.AsSpan(_count), x, y, w, h, u0, v0, u1, v1, r, g, b, a, layer));
    }

    private void Reserve(int floats)
    {
        if (_count + floats > _batch.Length)
        {
            Array.Resize(ref _batch, Math.Max(_batch.Length * 2, _count + floats));
        }
    }

    /// <summary>Takes the quads just written behind the batch into it, cut to the clip rectangle.</summary>
    private void Keep(int written)
    {
        _count += _clipped
            ? HudVertices.ClipQuads(_batch.AsSpan(_count, written), _clipLeft, _clipTop, _clipRight, _clipBottom)
            : written;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
