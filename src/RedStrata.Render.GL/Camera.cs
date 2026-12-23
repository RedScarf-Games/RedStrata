using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>
/// Viewer for a frame. Look direction: forward = (sin yaw * cos pitch, sin pitch, cos yaw * cos pitch); Y is up.
/// Perspective unless <see cref="OrthoHeight"/> is set.
/// </summary>
/// <param name="Eye">Eye position in world metres. A parallel view starts here too: nothing behind the near plane is drawn.</param>
/// <param name="Yaw">Yaw in radians; 0 faces +Z, PI/2 faces +X.</param>
/// <param name="Pitch">Pitch in radians, positive up.</param>
/// <param name="FovYRadians">Vertical field of view. Not used by a parallel view.</param>
/// <param name="Width">Viewport width in pixels.</param>
/// <param name="Height">Viewport height in pixels.</param>
public readonly record struct Camera(Double3 Eye, double Yaw, double Pitch, double FovYRadians, int Width, int Height)
{
    private readonly double _orthoHeight;
    private readonly double _near;
    private readonly double _far;
    private readonly double _focusDistance;

    /// <summary>Metres from the lower to the upper edge of a parallel (orthographic) view; 0 is a perspective view.</summary>
    public double OrthoHeight
    {
        get => _orthoHeight;
        init => _orthoHeight = Length(value, nameof(OrthoHeight));
    }

    /// <summary>Metres to the near clip plane; 0 is <see cref="CameraMatrices.Near"/>.</summary>
    public double Near
    {
        get => _near;
        init => _near = Length(value, nameof(Near));
    }

    /// <summary>Metres to the far clip plane; 0 is <see cref="CameraMatrices.Far"/>.</summary>
    public double Far
    {
        get => _far;
        init => _far = Length(value, nameof(Far));
    }

    /// <summary>
    /// Metres from the eye along the view direction to the point the camera looks at. Only fog uses it. A parallel view measures fog
    /// distances level from that point, because the eye may be anywhere on the line; a perspective view does so if
    /// <see cref="RenderEnvironment.FogFromFocus"/>. 0 is no such point: a parallel view then has no fog.
    /// </summary>
    public double FocusDistance
    {
        get => _focusDistance;
        init => _focusDistance = Length(value, nameof(FocusDistance));
    }

    /// <summary>
    /// The line of sight through a point of the viewport, in world metres. Pixels count from the upper left corner; the middle of the
    /// first pixel is (0.5, 0.5). <paramref name="direction"/> has length 1. A perspective line starts at the eye, a parallel one in the
    /// plane of the eye.
    /// </summary>
    /// <exception cref="InvalidOperationException">The viewport is empty.</exception>
    public void ScreenRay(double px, double py, out Double3 origin, out Double3 direction)
    {
        if (Width <= 0 || Height <= 0)
        {
            throw new InvalidOperationException("The camera has no viewport.");
        }

        // The angles are rounded as for the view matrix, so that the line fits the drawn picture and not only the ideal camera.
        (double sinYaw, double cosYaw) = Math.SinCos((float)Yaw);
        (double sinPitch, double cosPitch) = Math.SinCos((float)Pitch);
        var forward = new Double3(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
        // Right comes from the yaw alone, so it also holds straight up and down.
        var right = new Double3(-cosYaw, 0, sinYaw);
        var up = new Double3(-sinYaw * sinPitch, cosPitch, -cosYaw * sinPitch);
        double metresPerPixel = (_orthoHeight > 0 ? _orthoHeight : 2 * Math.Tan(FovYRadians / 2)) / Height;
        Double3 offset = (right * ((px - (Width / 2.0)) * metresPerPixel)) + (up * (((Height / 2.0) - py) * metresPerPixel));
        if (_orthoHeight > 0)
        {
            origin = Eye + offset;
            direction = forward;
        }
        else
        {
            origin = Eye;
            direction = (forward + offset).Normalized();
        }
    }

    private static double Length(double value, string name) =>
        double.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(name, value, "A length is finite and not negative.");
}
