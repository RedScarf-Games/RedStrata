using System;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;

namespace RedStrata.App;

/// <summary>What lies under the pointer.</summary>
public enum PointerOver : byte
{
    /// <summary>There is no pointer: no finger is down, the mouse is outside the window, or the game looks around with the mouse.</summary>
    None,
    World,

    /// <summary>An area of <see cref="Touch.TouchControls.Reserve"/>, or a menu is open.</summary>
    Ui,
}

/// <summary>
/// The mouse or the fingers as one pointer, see <see cref="InputMap.Pointer"/>. A press belongs to what it began on, up to and
/// including the frame of its release: <see cref="Over"/> does not change on the way.
/// </summary>
/// <param name="X">Window pixels from the left. With two fingers the point between them. Keeps the last value while there is no pointer.</param>
/// <param name="Y">Window pixels from the top.</param>
/// <param name="Over">What the pointer is over.</param>
/// <param name="Down">The left button or a finger is down, and the press began over the world.</param>
/// <param name="Pressed">
/// It went down in this frame. It may still become a drag or a pinch, so act on <paramref name="Clicked"/> and <see cref="Dragged"/>.
/// </param>
/// <param name="Clicked">It was released in this frame without having been a drag, a pinch or a hold.</param>
public readonly record struct PointerState(double X, double Y, PointerOver Over, bool Down, bool Pressed, bool Clicked)
{
    /// <summary>
    /// The left button or one finger is dragging over the world: true from the frame in which the press moved too far for a click up to and
    /// including the frame of its release, where <see cref="Down"/> is false. A second finger ends it at once, and what is left of two fingers
    /// never starts it, so a tool that acts on this and on <see cref="Clicked"/> stays out of a pinch. False for a finger that holds a button
    /// of <see cref="Touch.TouchControls.SetLook"/>.
    /// </summary>
    public bool Dragged { get; init; }

    /// <summary>Where the last <see cref="Pressed"/> was, in window pixels: a drag begins here, not where it was recognised.</summary>
    public double StartX { get; init; }

    /// <summary>Like <see cref="StartX"/>, from the top.</summary>
    public double StartY { get; init; }

    /// <summary>
    /// The line from the viewer through the pointer into the world, for a ray cast: <paramref name="direction"/> has length 1. Use the camera
    /// that draws the frame, and <see cref="Camera.Far"/> as the length: in a parallel view the line starts far above the ground.
    /// </summary>
    /// <exception cref="InvalidOperationException">The camera has no viewport, because the window is minimised.</exception>
    public void Ray(in Camera camera, out Double3 origin, out Double3 direction) => camera.ScreenRay(X, Y, out origin, out direction);

    /// <summary>
    /// Where the line of <see cref="Ray"/> meets the level plane at <paramref name="height"/>, for example the ground of a flat map or the
    /// height at which a drag began. False if the plane is not under the pointer: it points at the horizon or past it, the plane is behind the
    /// viewer or beyond <see cref="Camera.Far"/>, or the window is minimised. <paramref name="point"/> is then zero.
    /// </summary>
    public bool TryGetLevel(in Camera camera, double height, out Double3 point)
    {
        point = default;
        if (camera.Width <= 0 || camera.Height <= 0)
        {
            return false;
        }

        Ray(camera, out Double3 origin, out Double3 direction);
        double along = (height - origin.Y) / direction.Y; // Infinite or NaN for a level line.
        if (!(along > 0 && along <= (camera.Far > 0 ? camera.Far : CameraMatrices.Far)))
        {
            return false;
        }

        point = new Double3(origin.X + (direction.X * along), height, origin.Z + (direction.Z * along));
        return true;
    }
}
