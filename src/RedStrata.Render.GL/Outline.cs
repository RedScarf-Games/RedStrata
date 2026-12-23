using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Render.GL;

/// <summary>The segments of <see cref="LineRenderer.DrawOutline(in Camera, int, int, int, int, Func{int, int, double?}, uint, double)"/>.</summary>
internal static class Outline
{
    /// <summary>Two segments for each column of the four sides.</summary>
    public static int MostPoints(int width, int depth) => 8 * (width + depth);

    /// <summary>Writes the ends of the segments and returns how many points that are.</summary>
    public static int Build(Span<Double3> ends, int x, int z, int width, int depth, Func<int, int, double?> height)
    {
        int count = 0;
        Side(ends, ref count, height, x, z, x, z, width, alongX: true);
        Side(ends, ref count, height, x, z + depth - 1, x, z + depth, width, alongX: true);
        Side(ends, ref count, height, x, z, x, z, depth, alongX: false);
        Side(ends, ref count, height, x + width - 1, z, x + width, z, depth, alongX: false);
        return count;
    }

    // One side: the line starts at (fromX, fromZ) and runs beside the columns from (columnX, columnZ) on.
    private static void Side(Span<Double3> ends, ref int count, Func<int, int, double?> height, int columnX, int columnZ, int fromX, int fromZ,
        int length, bool alongX)
    {
        int stepX = alongX ? 1 : 0, stepZ = 1 - stepX;
        double? here = height(columnX, columnZ);
        for (int i = 0; i < length; i++)
        {
            double? next = i + 1 < length ? height(columnX + ((i + 1) * stepX), columnZ + ((i + 1) * stepZ)) : null;
            if (here is { } y)
            {
                double startX = (double)fromX + (i * stepX), startZ = (double)fromZ + (i * stepZ);
                var end = new Double3(startX + stepX, y, startZ + stepZ);
                ends[count++] = new Double3(startX, y, startZ);
                ends[count++] = end;
                if (next is { } other && other != y)
                {
                    ends[count++] = end;
                    ends[count++] = new Double3(end.X, other, end.Z);
                }
            }

            here = next;
        }
    }
}
