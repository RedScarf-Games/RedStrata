using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>
/// Draws straight line segments in the world, such as the outline of a brush over uneven land, a selection box or a line for debugging.
/// Lines are one pixel wide, of one colour, without light and fog, and hidden behind what was drawn before. They leave the depth as it is.
/// Owns its GL objects; not thread-safe.
/// </summary>
public sealed unsafe class LineRenderer : IDisposable, IGlResource
{
    /// <summary>Most segments of one <c>Draw</c>.</summary>
    public const int MaxSegments = 65536;

    /// <summary>The usual distance by which lines are moved towards the eye, in metres.</summary>
    public const double DefaultPull = 0.02;

    /// <summary>Longest side of the rectangle of <c>DrawOutline</c>, in columns.</summary>
    public const int MaxOutlineSide = 1024;

    private readonly GlApi _gl;
    private readonly ShaderProgram _program;
    private float[] _points = new float[64 * 3];
    private Double3[] _outline = [];
    private uint _array;
    private uint _buffer;
    private bool _disposed;

    /// <summary>Requires a current GL context.</summary>
    public LineRenderer(GlApi gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _program = new ShaderProgram(gl, VoxelShaders.LineVertexSource, VoxelShaders.OutlineFragmentSource);
        CreateBuffers();
        gl.Register(this);
    }

    /// <summary>
    /// Draws one segment for each pair of points into the bound framebuffer, after what may hide them. Sets the viewport, the depth test
    /// (less or equal) and no blending; depth writes are on and the test is "less" again afterwards.
    /// </summary>
    /// <param name="cam">Viewer and viewport size. An empty viewport draws nothing.</param>
    /// <param name="ends">The two ends of each segment in world metres: an even number, at most twice <see cref="MaxSegments"/>.</param>
    /// <param name="color">0xRRGGBB.</param>
    /// <param name="pull">
    /// Metres by which the lines are moved towards the eye for the depth test, so that a line on a surface is not lost in it; a perspective
    /// view adds a thousandth of the distance. The place on the screen stays. 0 or more.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The number of points is odd or too large, or a point is not finite. Nothing is drawn then.
    /// </exception>
    public void Draw(in Camera cam, ReadOnlySpan<Double3> ends, uint color, double pull = DefaultPull)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ends.Length % 2 != 0 || ends.Length > MaxSegments * 2)
        {
            throw new ArgumentException($"A segment has two ends, and one draw takes at most {MaxSegments} segments.", nameof(ends));
        }

        if (!(pull >= 0 && double.IsFinite(pull)))
        {
            throw new ArgumentOutOfRangeException(nameof(pull), pull, "The pull is finite and not negative.");
        }

        if (ends.Length == 0 || cam.Width <= 0 || cam.Height <= 0)
        {
            return;
        }

        if (ends.Length * 3 > _points.Length)
        {
            _points = new float[Math.Min(MaxSegments * 6, Math.Max(ends.Length * 3, _points.Length * 2))];
        }

        Double3 eye = cam.Eye;
        for (int i = 0; i < ends.Length; i++)
        {
            Double3 p = ends[i];
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
            {
                throw new ArgumentException($"Point {i} is not finite.", nameof(ends));
            }

            // The difference is made in double, so lines far from the origin do not shake.
            _points[i * 3] = (float)(p.X - eye.X);
            _points[(i * 3) + 1] = (float)(p.Y - eye.Y);
            _points[(i * 3) + 2] = (float)(p.Z - eye.Z);
        }

        Mat4 view = CameraMatrices.View(cam);
        Mat4 proj = CameraMatrices.Projection(cam);

        _gl.Viewport(0, 0, cam.Width, cam.Height);
        _gl.Enable(GlConst.DepthTest);
        _gl.DepthFunc(GlConst.LEqual);
        _gl.DepthMask(0);
        _gl.Disable(GlConst.Blend);

        _program.Use();
        _gl.UniformMatrix4fv(_program.Uniform("uView"), 1, 0, (float*)&view);
        _gl.UniformMatrix4fv(_program.Uniform("uProj"), 1, 0, (float*)&proj);
        _gl.Uniform1f(_program.Uniform("uPull"), (float)pull);
        _gl.Uniform1f(_program.Uniform("uParallel"), cam.OrthoHeight > 0 ? 1f : 0f);
        _gl.Uniform4f(_program.Uniform("uColor"), ((color >> 16) & 255) / 255f, ((color >> 8) & 255) / 255f, (color & 255) / 255f, 1f);

        _gl.BindVertexArray(_array);
        _gl.BindBuffer(GlConst.ArrayBuffer, _buffer);
        fixed (float* p = _points)
        {
            _gl.BufferData(GlConst.ArrayBuffer, (nint)ends.Length * 3 * sizeof(float), p, GlConst.StreamDraw);
        }

        _gl.DrawArrays(GlConst.Lines, 0, ends.Length);
        _gl.BindVertexArray(0);
        _gl.DepthMask(1);
        _gl.DepthFunc(GlConst.Less);
    }

    /// <summary>
    /// Draws the edge of a rectangle of columns of 1 x 1 m over uneven land, such as the outline of a brush: one line along the outer side of
    /// each column of the edge, at its height, and one up or down where the next column of that side has another height. Otherwise as
    /// <see cref="Draw"/>.
    /// </summary>
    /// <param name="cam">Viewer and viewport size.</param>
    /// <param name="x">Lowest column on the X axis, in world metres.</param>
    /// <param name="z">Lowest column on the Z axis.</param>
    /// <param name="width">Columns along X, 1 to <see cref="MaxOutlineSide"/>.</param>
    /// <param name="depth">Columns along Z, 1 to <see cref="MaxOutlineSide"/>.</param>
    /// <param name="height">
    /// The height in metres of the column (x, z), or null for one to leave out. Asked only for columns of the edge, during this call. Keep the
    /// delegate in a field: a new one each frame allocates.
    /// </param>
    /// <param name="color">0xRRGGBB.</param>
    /// <param name="pull">As for <see cref="Draw"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle or the pull is out of range.</exception>
    /// <exception cref="ArgumentException">A height is not finite.</exception>
    public void DrawOutline(in Camera cam, int x, int z, int width, int depth, Func<int, int, double?> height, uint color,
        double pull = DefaultPull)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(height);
        CheckRectangle(x, z, width, depth);
        int most = Outline.MostPoints(width, depth);
        if (most > _outline.Length)
        {
            _outline = new Double3[Math.Max(most, _outline.Length * 2)];
        }

        int count = Outline.Build(_outline, x, z, width, depth, height);
        Draw(cam, _outline.AsSpan(0, count), color, pull);
    }

    /// <summary>The edge of a rectangle of columns, all at one height, such as the plan of a building.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle or the pull is out of range.</exception>
    /// <exception cref="ArgumentException">The level is not finite.</exception>
    public void DrawOutline(in Camera cam, int x, int z, int width, int depth, double level, uint color, double pull = DefaultPull)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CheckRectangle(x, z, width, depth);
        double right = (double)x + width, back = (double)z + depth;
        Double3 a = new(x, level, z), b = new(right, level, z), c = new(right, level, back), d = new(x, level, back);
        Span<Double3> ends = [a, b, b, c, c, d, d, a];
        Draw(cam, ends, color, pull);
    }

    private static void CheckRectangle(int x, int z, int width, int depth)
    {
        if (width < 1 || width > MaxOutlineSide || x > int.MaxValue - width)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, $"A side of an outline has 1 to {MaxOutlineSide} columns.");
        }

        if (depth < 1 || depth > MaxOutlineSide || z > int.MaxValue - depth)
        {
            throw new ArgumentOutOfRangeException(nameof(depth), depth, $"A side of an outline has 1 to {MaxOutlineSide} columns.");
        }
    }

    /// <summary>Deletes the program and the buffer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gl.Unregister(this);
        _program.Dispose();
        uint array = _array, buffer = _buffer;
        _gl.DeleteVertexArrays(1, &array);
        _gl.DeleteBuffers(1, &buffer);
    }

    void IGlResource.Forget() => _array = _buffer = 0;

    void IGlResource.Create(GlApi gl) => CreateBuffers();

    private void CreateBuffers()
    {
        uint array = 0, buffer = 0;
        _gl.GenVertexArrays(1, &array);
        _gl.GenBuffers(1, &buffer);
        _array = array;
        _buffer = buffer;
        _gl.BindVertexArray(array);
        _gl.BindBuffer(GlConst.ArrayBuffer, buffer);
        _gl.VertexAttribPointer(0, 3, GlConst.Float, 0, 3 * sizeof(float), null);
        _gl.EnableVertexAttribArray(0);
        _gl.BindVertexArray(0);
    }
}
