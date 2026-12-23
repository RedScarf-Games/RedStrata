using System;

namespace RedStrata.Render.GL;

/// <summary>
/// The pass for land behind the near land, drawn first: everything drawn with <see cref="Camera"/> between <see cref="Begin"/> and
/// <see cref="Dispose"/>. A perspective view gets a depth range of its own, because the land is too far for one: the end clears the depth and
/// only the depth, so all of it lies behind everything drawn afterwards. A parallel view keeps one linear range, so near and far land hide each
/// other by distance.
/// </summary>
/// <remarks>
/// <para>A frame: <see cref="VoxelRenderer.BeginFrame"/> with the camera of the near land, the sky with the same camera, the far pass in a
/// using block, then <see cref="VoxelRenderer.Render"/> with <b>clear: false</b> (true would wipe the far land), meshes and the rest.</para>
/// <para>Give both passes the same <see cref="RenderEnvironment"/>: fog and light are then the same on both sides of the border, because fog is
/// measured from the eye, or from the focus of a parallel view, and not by depth. The fog end belongs to the far distance.</para>
/// <para>The far pass must reach nearer than the near land is loaded, or the sky shows between them; where both have land, the near land wins.
/// Nothing closer than the near distance of the far pass is drawn in it, and nothing beyond the far distance of the game's camera (512 m if
/// unset) in the near pass.</para>
/// <para>Limit of a perspective view: near land is painted over far land even where the far land stands in front of it. That shows only when
/// the eye is outside the loaded near land and far land rises between the two.</para>
/// <para>A parallel view has no such limit. Both passes use the near and far distances of the game's camera, so <see cref="Camera.Far"/> must
/// cover the far land too. The far land is pushed back by <see cref="ParallelPush"/> metres, so that the near land wins where both have the same
/// ground.</para>
/// </remarks>
public readonly unsafe ref struct FarPass
{
    /// <summary>
    /// Near distance of the far pass of a perspective view. With a 24-bit depth the steps at 4 km are then about 6 cm; half this distance
    /// doubles them.
    /// </summary>
    public const double DefaultNear = 16;

    /// <summary>Metres that a parallel view pushes the far land away from the eye.</summary>
    public const double ParallelPush = 0.25;

    private const int DepthSteps = 1 << 24; // Of a 24-bit depth buffer: the unit of a polygon offset.

    private readonly GlApi? _gl;
    private readonly bool _parallel;

    /// <summary>The camera for everything in this pass: that of the game with the near and far distances of the pass.</summary>
    public Camera Camera { get; }

    private FarPass(GlApi gl, Camera camera, bool parallel)
    {
        _gl = gl;
        gl.InFarPass = true;
        _parallel = parallel;
        Camera = camera;
    }

    /// <summary>
    /// Starts the far pass in the bound framebuffer; colour and depth stay as they are. In a parallel view it turns on the polygon offset for
    /// filled triangles, which <see cref="Dispose"/> turns off.
    /// </summary>
    /// <param name="gl">The context.</param>
    /// <param name="cam">The camera of the frame. Its own near and far distances are those of the near pass.</param>
    /// <param name="far">
    /// Metres to the end of the far land, beyond the near distance of the pass. A parallel view ends at the far distance of
    /// <paramref name="cam"/> instead.
    /// </param>
    /// <param name="near">
    /// Metres to the start of the pass in a perspective view. A parallel view keeps the near distance of <paramref name="cam"/>: its depth is
    /// equally exact everywhere, and land close to the eye belongs to the picture.
    /// </param>
    public static FarPass Begin(GlApi gl, in Camera cam, double far, double near = DefaultNear)
    {
        ArgumentNullException.ThrowIfNull(gl);
        if (!(near > 0 && double.IsFinite(near)))
        {
            throw new ArgumentOutOfRangeException(nameof(near), near, "The near distance is positive and finite.");
        }

        double start = cam.OrthoHeight > 0 ? (cam.Near > 0 ? cam.Near : CameraMatrices.Near) : near;
        if (!(far > start && double.IsFinite(far)))
        {
            throw new ArgumentOutOfRangeException(nameof(far), far, "The far distance is finite and beyond the near one.");
        }

        if (cam.OrthoHeight <= 0)
        {
            return new FarPass(gl, cam with { Near = start, Far = far }, parallel: false);
        }

        // The depths of both passes are compared, so they must mean the same distances.
        double end = cam.Far > 0 ? cam.Far : CameraMatrices.Far;
        gl.Enable(GlConst.PolygonOffsetFill);
        gl.PolygonOffset(1f, (float)(ParallelPush / Math.Max(end - start, 1) * DepthSteps));
        return new FarPass(gl, cam with { Near = start, Far = end }, parallel: true);
    }

    /// <summary>
    /// Ends the pass and leaves depth writes on. A perspective view clears the depth of the bound framebuffer; a parallel view keeps it and
    /// turns the polygon offset off.
    /// </summary>
    public void Dispose()
    {
        if (_gl is null)
        {
            return;
        }

        _gl.InFarPass = false;
        _gl.DepthMask(1); // A clear skips the depth while depth writes are off.
        if (_parallel)
        {
            _gl.Disable(GlConst.PolygonOffsetFill);
        }
        else
        {
            _gl.Clear(GlConst.DepthBufferBit);
        }
    }
}
