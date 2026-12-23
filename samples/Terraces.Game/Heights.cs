using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>The four corners of the ground on a column, in 1/256 m. Where the land has steps they are equal.</summary>
/// <param name="H00">Corner (x, z).</param>
/// <param name="H10">Corner (x + 1, z).</param>
/// <param name="H01">Corner (x, z + 1).</param>
/// <param name="H11">Corner (x + 1, z + 1).</param>
public readonly record struct GroundCorners(int H00, int H10, int H01, int H11)
{
    public int Lowest => Math.Min(Math.Min(H00, H10), Math.Min(H01, H11));
    public int Highest => Math.Max(Math.Max(H00, H10), Math.Max(H01, H11));
}

/// <summary>
/// Where the ground is that the player sees and walks on. The tools set one height for each column, which
/// <see cref="VoxelWorld.TryGetSurface"/> reads. On smooth land the ground slopes from there to the heights of the columns around it.
/// </summary>
public static class Heights
{
    /// <summary>The corners of the ground on a column. False when there is no land.</summary>
    public static bool TryGetCorners(VoxelWorld land, int x, int z, out GroundCorners corners)
    {
        bool found = TryGetTop(land, x, z, out int floor, out LandShape shape);
        corners = found ? new GroundCorners(floor + shape.H00, floor + shape.H10, floor + shape.H01, floor + shape.H11) : default;
        return found;
    }

    /// <summary>Height of the ground at a point in metres. Null when there is no land.</summary>
    public static double? At(VoxelWorld land, double x, double z)
    {
        (int cx, int cz) = ((int)Math.Floor(x), (int)Math.Floor(z));
        return TryGetTop(land, cx, cz, out int floor, out LandShape shape) ? (floor + shape.HeightAt(x - cx, z - cz)) / SmoothLand.Unit : null;
    }

    /// <summary>The lowest and the highest ground on a rectangle of columns. False when there is no land on one of them.</summary>
    public static bool TryGetRange(VoxelWorld land, int x, int z, int width, int depth, out Fixed low, out Fixed high)
    {
        (int lowest, int highest) = (int.MaxValue, int.MinValue);
        for (int cz = z; cz < z + depth; cz++)
        {
            for (int cx = x; cx < x + width; cx++)
            {
                if (!TryGetCorners(land, cx, cz, out GroundCorners corners))
                {
                    (low, high) = (default, default);
                    return false;
                }

                (lowest, highest) = (Math.Min(lowest, corners.Lowest), Math.Max(highest, corners.Highest));
            }
        }

        (low, high) = (new Fixed(lowest), new Fixed(highest));
        return true;
    }

    /// <summary>
    /// The edge of a brush along the slopes of the ground, as pairs of ends of lines. Where two columns do not join, a line goes up or down the
    /// cliff between them.
    /// </summary>
    public static void AddOutline(VoxelWorld land, Brush brush, List<Double3> ends)
    {
        (int size, int last) = (brush.Size, brush.Size - 1);
        AddSide(0, 0, far: 0, 1, 0, static c => (c.H00, c.H10));
        AddSide(0, last, far: 1, 1, 0, static c => (c.H01, c.H11));
        AddSide(0, 0, far: 0, 0, 1, static c => (c.H00, c.H01));
        AddSide(last, 0, far: 1, 0, 1, static c => (c.H10, c.H11));

        void AddSide(int x, int z, int far, int stepX, int stepZ, Func<GroundCorners, (int, int)> edge)
        {
            Double3? before = null;
            for (int i = 0; i < size; i++)
            {
                (int cx, int cz) = (brush.X + x + (i * stepX), brush.Z + z + (i * stepZ));
                if (!TryGetCorners(land, cx, cz, out GroundCorners corners))
                {
                    before = null;
                    continue;
                }

                // The far sides of the brush lie on the far edges of their columns.
                (int from, int to) = edge(corners);
                (double left, double near) = (cx + (far * stepZ), cz + (far * stepX));
                var a = new Double3(left, from / (double)SmoothLand.Unit, near);
                var b = new Double3(left + stepX, to / (double)SmoothLand.Unit, near + stepZ);
                if (before is { } end && end != a) ends.AddRange([end, a]);
                ends.AddRange([a, b]);
                before = b;
            }
        }
    }

    /// <summary>The body of the highest cell of a column, and the height of its floor in 1/256 m.</summary>
    private static bool TryGetTop(VoxelWorld land, int x, int z, out int floor, out LandShape shape)
    {
        (floor, shape) = (0, default);
        if (!land.TryGetSurface(x, z, out Fixed top, out _)) return false;
        int y = (top.Raw - 1) >> Fixed.Shift;
        floor = y << Fixed.Shift;
        shape = land.ShapeAt(new Int3(x, y, z));
        return true;
    }
}
