using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RedStrata.Render.GL;

/// <summary>Column-major 4x4 single-precision matrix (16 floats, element [col * 4 + row]).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Mat4
{
    // Spelled out on purpose: as an [InlineArray(16)] only element 0 survived a copy in a Release build on Android.
    private float _e0, _e1, _e2, _e3, _e4, _e5, _e6, _e7, _e8, _e9, _e10, _e11, _e12, _e13, _e14, _e15;

    /// <summary>Element <paramref name="index"/> (0..15) in column-major order.</summary>
    public float this[int index]
    {
        readonly get => Unsafe.Add(ref Unsafe.AsRef(in _e0), Checked(index));
        set => Unsafe.Add(ref _e0, Checked(index)) = value;
    }

    private static int Checked(int index)
        => (uint)index < 16u ? index : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Returns the identity matrix.</summary>
    public static Mat4 Identity()
    {
        Mat4 m = default;
        m[0] = 1f;
        m[5] = 1f;
        m[10] = 1f;
        m[15] = 1f;
        return m;
    }

    /// <summary>OpenGL-style perspective projection (clip z in [-w, w]).</summary>
    /// <param name="fovYRadians">Vertical field of view in radians.</param>
    /// <param name="aspect">Viewport width divided by height.</param>
    /// <param name="near">Positive near plane distance.</param>
    /// <param name="far">Positive far plane distance.</param>
    public static Mat4 Perspective(float fovYRadians, float aspect, float near, float far)
    {
        float f = 1f / MathF.Tan(fovYRadians * 0.5f);
        Mat4 m = default;
        m[0] = f / aspect;
        m[5] = f;
        m[10] = (far + near) / (near - far);
        m[11] = -1f;
        m[14] = 2f * far * near / (near - far);
        return m;
    }

    /// <summary>OpenGL-style parallel projection centred on the view axis.</summary>
    /// <param name="height">Metres from the lower to the upper edge of the view.</param>
    /// <param name="aspect">Viewport width divided by height.</param>
    /// <param name="near">Distance of the near plane.</param>
    /// <param name="far">Distance of the far plane, beyond the near one.</param>
    public static Mat4 Orthographic(float height, float aspect, float near, float far)
    {
        Mat4 m = default;
        m[0] = 2f / (height * aspect);
        m[5] = 2f / height;
        m[10] = 2f / (near - far);
        m[14] = (far + near) / (near - far);
        m[15] = 1f;
        return m;
    }

    /// <summary>Rotation-only view matrix for a camera at the origin (Y up).</summary>
    /// <param name="yaw">Yaw in radians; 0 faces +Z, PI/2 faces +X.</param>
    /// <param name="pitch">Pitch in radians; positive looks up.</param>
    public static Mat4 View(float yaw, float pitch)
    {
        float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
        float cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);
        float fx = sy * cp, fy = sp, fz = cy * cp;      // forward
        // s = normalize(cross(forward, up)), up = (0,1,0). Taken from the yaw, so it also holds straight up and down.
        float sx = -cy, sz = sy;
        // u = cross(s, forward)
        float ux = -sz * fy, uy = sz * fx - sx * fz, uz = sx * fy;

        Mat4 m = default;
        m[0] = sx;  m[4] = 0f; m[8] = sz;
        m[1] = ux;  m[5] = uy; m[9] = uz;
        m[2] = -fx; m[6] = -fy; m[10] = -fz;
        m[15] = 1f;
        return m;
    }

    /// <summary>Returns a * b (column-major product).</summary>
    public static Mat4 Multiply(in Mat4 a, in Mat4 b)
    {
        Mat4 r = default;
        for (int col = 0; col < 4; col++)
        {
            for (int row = 0; row < 4; row++)
            {
                float sum = 0f;
                for (int k = 0; k < 4; k++)
                {
                    sum += a[k * 4 + row] * b[col * 4 + k];
                }
                r[col * 4 + row] = sum;
            }
        }
        return r;
    }
}
