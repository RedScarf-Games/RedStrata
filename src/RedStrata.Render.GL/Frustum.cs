using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RedStrata.Render.GL;

/// <summary>Six normalised frustum planes (xyz normal, w distance); a point p is inside when dot(n, p) + w &gt;= 0.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct Frustum
{
    // Spelled out on purpose, like Mat4: inline arrays lose elements in a Release build on Android.
    private Vector4 _p0, _p1, _p2, _p3, _p4, _p5;

    /// <summary>Plane <paramref name="index"/> (0..5): left, right, bottom, top, near, far.</summary>
    public Vector4 this[int index]
    {
        readonly get => Unsafe.Add(ref Unsafe.AsRef(in _p0), Checked(index));
        set => Unsafe.Add(ref _p0, Checked(index)) = value;
    }

    private static int Checked(int index)
        => (uint)index < 6u ? index : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Extracts the planes from a combined view-projection matrix (Gribb/Hartmann).</summary>
    public static Frustum FromViewProjection(in Mat4 m)
    {
        Frustum f = default;
        f[0] = Normalise(Row(m, 3) + Row(m, 0)); // left
        f[1] = Normalise(Row(m, 3) - Row(m, 0)); // right
        f[2] = Normalise(Row(m, 3) + Row(m, 1)); // bottom
        f[3] = Normalise(Row(m, 3) - Row(m, 1)); // top
        f[4] = Normalise(Row(m, 3) + Row(m, 2)); // near (GL clip z >= -w)
        f[5] = Normalise(Row(m, 3) - Row(m, 2)); // far
        return f;
    }

    /// <summary>Returns true unless the axis-aligned box lies entirely outside one plane.</summary>
    /// <param name="minX">Box minimum X.</param>
    /// <param name="minY">Box minimum Y.</param>
    /// <param name="minZ">Box minimum Z.</param>
    /// <param name="maxX">Box maximum X.</param>
    /// <param name="maxY">Box maximum Y.</param>
    /// <param name="maxZ">Box maximum Z.</param>
    public bool IntersectsBox(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
    {
        for (int i = 0; i < 6; i++)
        {
            Vector4 n = this[i];
            float px = n.X >= 0f ? maxX : minX;
            float py = n.Y >= 0f ? maxY : minY;
            float pz = n.Z >= 0f ? maxZ : minZ;
            if (n.X * px + n.Y * py + n.Z * pz + n.W < 0f)
            {
                return false;
            }
        }
        return true;
    }

    private static Vector4 Row(in Mat4 m, int row)
    {
        return new Vector4(m[row], m[4 + row], m[8 + row], m[12 + row]);
    }

    private static Vector4 Normalise(Vector4 p)
    {
        float len = MathF.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        if (len < 1e-12f)
        {
            return p;
        }
        float inv = 1f / len;
        return new Vector4(p.X * inv, p.Y * inv, p.Z * inv, p.W * inv);
    }
}
