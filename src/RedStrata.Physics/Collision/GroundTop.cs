using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Collision;

/// <summary>
/// Sloped top of the land in one column: two triangles over a cell of 1 m x 1 m. All below it, down to the box of the column, is solid.
/// </summary>
/// <param name="X">Column.</param>
/// <param name="Z">Column.</param>
/// <param name="H00">Height of the corner (X, Z).</param>
/// <param name="H10">Height of the corner (X + 1, Z).</param>
/// <param name="H01">Height of the corner (X, Z + 1).</param>
/// <param name="H11">Height of the corner (X + 1, Z + 1).</param>
public readonly record struct GroundTop(int X, int Z, double H00, double H10, double H01, double H11)
{
    /// <summary>The triangles meet along the line from (X, Z) to (X + 1, Z + 1), else along the other one: where the ends differ less.</summary>
    private bool SplitsFromLowCorner => Math.Abs(H00 - H11) <= Math.Abs(H10 - H01);

    /// <summary>All corners are equally high.</summary>
    public bool IsFlat => H00 == H10 && H00 == H01 && H00 == H11;

    /// <summary>The lowest corner. The collision box of the column ends there.</summary>
    public double Lowest => Math.Min(Math.Min(H00, H10), Math.Min(H01, H11));

    /// <summary>Height at a point. One outside of the column counts as the nearest one inside.</summary>
    public double HeightAt(double x, double z)
    {
        x = Math.Clamp(x - X, 0, 1);
        z = Math.Clamp(z - Z, 0, 1);
        if (SplitsFromLowCorner)
        {
            return x >= z
                ? H00 + ((H10 - H00) * x) + ((H11 - H10) * z)
                : H00 + ((H01 - H00) * z) + ((H11 - H01) * x);
        }

        return x + z <= 1
            ? H00 + ((H10 - H00) * x) + ((H01 - H00) * z)
            : H11 + ((H01 - H11) * (1 - x)) + ((H10 - H11) * (1 - z));
    }

    /// <summary>Unit normal of the triangle at a point, pointing up.</summary>
    public Double3 NormalAt(double x, double z)
    {
        x = Math.Clamp(x - X, 0, 1);
        z = Math.Clamp(z - Z, 0, 1);
        bool lower = SplitsFromLowCorner ? x >= z : x + z <= 1;
        double alongX = lower ? H10 - H00 : H11 - H01;
        double alongZ = SplitsFromLowCorner == lower ? H11 - H10 : H01 - H00;
        return new Double3(-alongX, 1, -alongZ).Normalized();
    }
}
