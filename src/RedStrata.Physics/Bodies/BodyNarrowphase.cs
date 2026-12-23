using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Bodies;

/// <summary>Overlap tests between box and sphere shapes. Normals point from A to B.</summary>
internal static class BodyNarrowphase
{
    /// <summary>
    /// Tests two shapes. For spheres <paramref name="ha"/>.X holds the radius. Returns false when they do not overlap.
    /// </summary>
    public static bool Collide(BodyShape ka, Double3 ca, Double3 ha, BodyShape kb, Double3 cb, Double3 hb,
        out Double3 n, out double depth)
    {
        if (ka == BodyShape.Box && kb == BodyShape.Box) return BoxBox(ca, ha, cb, hb, out n, out depth);
        if (ka == BodyShape.Sphere && kb == BodyShape.Sphere) return SphereSphere(ca, ha.X, cb, hb.X, out n, out depth);
        if (ka == BodyShape.Box) return BoxSphere(ca, ha, cb, hb.X, out n, out depth);

        if (BoxSphere(cb, hb, ca, ha.X, out n, out depth))
        {
            n = -n;
            return true;
        }
        return false;
    }

    private static bool BoxBox(Double3 ca, Double3 ha, Double3 cb, Double3 hb, out Double3 n, out double depth)
    {
        Double3 d = cb - ca;
        double ox = ha.X + hb.X - Math.Abs(d.X);
        double oy = ha.Y + hb.Y - Math.Abs(d.Y);
        double oz = ha.Z + hb.Z - Math.Abs(d.Z);
        n = default;
        depth = 0;
        if (ox <= 0 || oy <= 0 || oz <= 0) return false;

        if (ox <= oy && ox <= oz)
        {
            depth = ox;
            n = new Double3(d.X >= 0 ? 1 : -1, 0, 0);
        }
        else if (oy <= oz)
        {
            depth = oy;
            n = new Double3(0, d.Y >= 0 ? 1 : -1, 0);
        }
        else
        {
            depth = oz;
            n = new Double3(0, 0, d.Z >= 0 ? 1 : -1);
        }
        return true;
    }

    private static bool SphereSphere(Double3 ca, double ra, Double3 cb, double rb, out Double3 n, out double depth)
    {
        Double3 d = cb - ca;
        double dist = d.Length;
        double sum = ra + rb;
        n = default;
        depth = 0;
        if (dist >= sum) return false;
        depth = sum - dist;
        n = dist > 1e-12 ? d / dist : new Double3(0, 1, 0);
        return true;
    }

    /// <summary>Box (centre c, half h) against sphere (centre s, radius r). Normal points from the box to the sphere.</summary>
    private static bool BoxSphere(Double3 c, Double3 h, Double3 s, double r, out Double3 n, out double depth)
    {
        Double3 d = s - c;
        n = default;
        depth = 0;
        bool inside = Math.Abs(d.X) <= h.X && Math.Abs(d.Y) <= h.Y && Math.Abs(d.Z) <= h.Z;
        if (inside)
        {
            double px = h.X - Math.Abs(d.X) + r;
            double py = h.Y - Math.Abs(d.Y) + r;
            double pz = h.Z - Math.Abs(d.Z) + r;
            int axis;
            if (px <= py && px <= pz)
            {
                axis = 0;
                depth = px;
            }
            else if (py <= pz)
            {
                axis = 1;
                depth = py;
            }
            else
            {
                axis = 2;
                depth = pz;
            }
            double sign = d[axis] >= 0 ? 1 : -1;
            n = axis == 0 ? new Double3(sign, 0, 0) : axis == 1 ? new Double3(0, sign, 0) : new Double3(0, 0, sign);
            return true;
        }

        Double3 q = new(Math.Clamp(d.X, -h.X, h.X), Math.Clamp(d.Y, -h.Y, h.Y), Math.Clamp(d.Z, -h.Z, h.Z));
        Double3 delta = d - q;
        double dist = delta.Length;
        if (dist >= r) return false;
        n = delta / dist;
        depth = r - dist;
        return true;
    }
}
