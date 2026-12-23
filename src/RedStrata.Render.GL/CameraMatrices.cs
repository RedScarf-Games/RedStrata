using System;

namespace RedStrata.Render.GL;

/// <summary>Camera matrix helpers shared by the voxel and outline passes.</summary>
public static class CameraMatrices
{
    /// <summary>Near clip plane distance in blocks.</summary>
    public const float Near = 0.05f;

    /// <summary>Far clip plane distance in blocks.</summary>
    public const float Far = 512f;

    /// <summary>Rotation-only view matrix; the eye is subtracted per section instead of translating the view.</summary>
    public static Mat4 View(in Camera cam) => Mat4.View((float)cam.Yaw, (float)cam.Pitch);

    /// <summary>Perspective or parallel projection for the camera's aspect ratio and clip planes.</summary>
    /// <exception cref="ArgumentException">The far plane is not beyond the near one.</exception>
    public static Mat4 Projection(in Camera cam)
    {
        float near = cam.Near > 0 ? (float)cam.Near : Near;
        float far = cam.Far > 0 ? (float)cam.Far : Far;
        if (!(far > near))
        {
            throw new ArgumentException("The far plane must be beyond the near plane.", nameof(cam));
        }

        float aspect = cam.Width / (float)cam.Height;
        return cam.OrthoHeight > 0
            ? Mat4.Orthographic((float)cam.OrthoHeight, aspect, near, far)
            : Mat4.Perspective((float)cam.FovYRadians, aspect, near, far);
    }

    /// <summary>
    /// The uniform uOverlap: how far the quads of a section reach over their edges, as metres for each metre of depth, or as metres in a
    /// parallel view. That is the same part of a pixel everywhere.
    /// </summary>
    internal static float Overlap(in Camera cam, double pixels)
    {
        double height = cam.OrthoHeight > 0 ? cam.OrthoHeight : 2 * Math.Tan(cam.FovYRadians / 2);
        return (float)(pixels * height / Math.Max(1, cam.Height));
    }

    /// <summary>
    /// The uniform uFog of the lit shaders. w is 0 for distances from the eye. It is 1 in a parallel view, and in a perspective one with a
    /// focus if <paramref name="fromFocus"/>: distances are then level ones from (x, y), the focus on the X and Z axes relative to the eye,
    /// times z, which is 0 without a focus.
    /// </summary>
    internal static void Fog(in Camera cam, bool fromFocus, out float x, out float y, out float z, out float w)
    {
        x = y = z = w = 0f;
        if (cam.OrthoHeight <= 0 && !(fromFocus && cam.FocusDistance > 0))
        {
            return;
        }

        w = 1f;
        if (cam.FocusDistance > 0)
        {
            (double sin, double cos) = Math.SinCos(cam.Yaw);
            double level = cam.FocusDistance * Math.Cos(cam.Pitch);
            x = (float)(sin * level);
            y = (float)(cos * level);
            z = 1f;
        }
    }
}
