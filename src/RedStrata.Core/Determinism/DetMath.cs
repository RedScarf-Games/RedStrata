using System;

namespace RedStrata.Core.Determinism;

/// <summary>
/// Transcendental functions computed only with IEEE-exact operations (+ − × ÷, floor, scaling by powers of two),
/// so results are bit-identical on Windows, Linux, Android and consoles. <see cref="Math.Sin"/> and friends call the
/// platform C runtime and may differ in the last bits; deterministic code must use this class instead.
/// Algorithms follow fdlibm (range reduction + minimax polynomials); accuracy is within a few ulp for normal inputs.
/// </summary>
public static class DetMath
{
    public const double Pi = 3.14159265358979311600e+00;
    public const double TwoPi = 6.28318530717958623200e+00;
    public const double HalfPi = 1.57079632679489655800e+00;

    private const double InvPiO2 = 6.36619772367581382433e-01;
    private const double PiO2Hi = 1.57079632673412561417e+00;
    private const double PiO2Lo = 6.07710050650619224932e-11;

    private const double S1 = -1.66666666666666324348e-01, S2 = 8.33333333332248946124e-03, S3 = -1.98412698298579493134e-04;
    private const double S4 = 2.75573137070700676789e-06, S5 = -2.50507602534068634195e-08, S6 = 1.58969099521155010221e-10;
    private const double C1 = 4.16666666666666019037e-02, C2 = -1.38888888888741095749e-03, C3 = 2.48015872894767294178e-05;
    private const double C4 = -2.75573143513906633035e-07, C5 = 2.08757232129817482790e-09, C6 = -1.13596475577881948265e-11;

    private const double Ln2Hi = 6.93147180369123816490e-01;
    private const double Ln2Lo = 1.90821492927058770002e-10;
    private const double InvLn2 = 1.44269504088896338700e+00;

    public static double Sqrt(double x) => Math.Sqrt(x); // IEEE 754 requires a correctly rounded square root.

    public static double Sin(double x) => SinCosQuadrant(x, 0);

    public static double Cos(double x) => SinCosQuadrant(x, 1);

    public static double Tan(double x) => Sin(x) / Cos(x);

    private static double SinCosQuadrant(double x, int shift)
    {
        if (!double.IsFinite(x)) return double.NaN;
        double k = Math.Floor(x * InvPiO2 + 0.5);
        double r = (x - k * PiO2Hi) - k * PiO2Lo;
        int quadrant = (int)((long)k & 3) + shift;
        return (quadrant & 3) switch
        {
            0 => KernelSin(r),
            1 => KernelCos(r),
            2 => -KernelSin(r),
            _ => -KernelCos(r),
        };
    }

    private static double KernelSin(double x)
    {
        double z = x * x;
        double v = z * x;
        double r = S2 + z * (S3 + z * (S4 + z * (S5 + z * S6)));
        return x + v * (S1 + z * r);
    }

    private static double KernelCos(double x)
    {
        double z = x * x;
        double r = z * (C1 + z * (C2 + z * (C3 + z * (C4 + z * (C5 + z * C6)))));
        double hz = 0.5 * z;
        double w = 1.0 - hz;
        return w + (((1.0 - w) - hz) + z * r);
    }

    public static double Exp(double x)
    {
        if (double.IsNaN(x)) return x;
        if (x > 709.782712893383973096) return double.PositiveInfinity;
        if (x < -745.13321910194110842) return 0.0;
        double k = Math.Floor(x * InvLn2 + 0.5);
        double r = (x - k * Ln2Hi) - k * Ln2Lo;
        // Taylor series for |r| <= 0.3466: truncation error below 1e-16 relative.
        double p = 1.0 + r * (1.0 + r * (1.0 / 2 + r * (1.0 / 6 + r * (1.0 / 24 + r * (1.0 / 120 + r * (1.0 / 720 +
                   r * (1.0 / 5040 + r * (1.0 / 40320 + r * (1.0 / 362880 + r * (1.0 / 3628800 + r * (1.0 / 39916800 +
                   r * (1.0 / 479001600))))))))))));
        return Math.ScaleB(p, (int)k);
    }

    public static double Log(double x)
    {
        if (double.IsNaN(x) || x < 0) return double.NaN;
        if (x == 0) return double.NegativeInfinity;
        if (double.IsPositiveInfinity(x)) return x;

        int e = 0;
        long bits = BitConverter.DoubleToInt64Bits(x);
        if ((bits >> 52) == 0)
        {
            // Subnormal: scale into the normal range first (exact).
            x *= 18014398509481984.0; // 2^54
            e = -54;
            bits = BitConverter.DoubleToInt64Bits(x);
        }
        e += (int)((bits >> 52) & 0x7FF) - 1023;
        double m = BitConverter.Int64BitsToDouble((bits & 0x000F_FFFF_FFFF_FFFFL) | 0x3FF0_0000_0000_0000L);
        if (m > 1.41421356237309514547)
        {
            m *= 0.5;
            e++;
        }

        double f = m - 1.0;
        double s = f / (2.0 + f);
        double z = s * s;
        // log(m) = 2 atanh(s) = 2(s + s^3/3 + s^5/5 + ...), |s| <= 0.1716.
        double series = z * (1.0 / 3 + z * (1.0 / 5 + z * (1.0 / 7 + z * (1.0 / 9 + z * (1.0 / 11 + z * (1.0 / 13 +
                        z * (1.0 / 15 + z * (1.0 / 17 + z * (1.0 / 19)))))))));
        double logm = 2.0 * s + 2.0 * s * series;
        return e * Ln2Hi + (logm + e * Ln2Lo);
    }

    public static double Pow(double x, double y)
    {
        if (y == 0) return 1.0;
        if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
        if (x == 0) return y > 0 ? 0.0 : double.PositiveInfinity;
        if (x > 0) return Exp(y * Log(x));
        // Negative base: defined only for integer exponents.
        if (Math.Floor(y) != y) return double.NaN;
        double r = Exp(y * Log(-x));
        bool odd = Math.Abs(y) < 9007199254740992.0 && ((long)y & 1) == 1;
        return odd ? -r : r;
    }

    private static readonly double[] AtanHi = [4.63647609000806093515e-01, 7.85398163397448278999e-01, 9.82793723247329054082e-01, 1.57079632679489655800e+00];
    private static readonly double[] AtanLo = [2.26987774529616870924e-17, 3.06161699786838301793e-17, 1.39033110312309984516e-17, 6.12323399573676603587e-17];

    public static double Atan(double x)
    {
        if (double.IsNaN(x)) return x;
        bool negative = x < 0;
        double ax = Math.Abs(x);
        int id;
        if (ax >= 2.4375)
        {
            if (double.IsPositiveInfinity(ax)) return negative ? -HalfPi : HalfPi;
            id = 3;
            ax = -1.0 / ax;
        }
        else if (ax < 0.4375)
        {
            id = -1;
        }
        else if (ax < 1.1875)
        {
            if (ax < 0.6875)
            {
                id = 0;
                ax = (2.0 * ax - 1.0) / (2.0 + ax);
            }
            else
            {
                id = 1;
                ax = (ax - 1.0) / (ax + 1.0);
            }
        }
        else
        {
            id = 2;
            ax = (ax - 1.5) / (1.0 + 1.5 * ax);
        }

        double z = ax * ax;
        double w = z * z;
        double s1 = z * (3.33333333333329318027e-01 + w * (1.42857142725034663711e-01 + w * (9.09088713343650656196e-02 +
                    w * (6.66107313738753120669e-02 + w * (4.97687799461593236017e-02 + w * 1.62858201153657823623e-02)))));
        double s2 = w * (-1.99999999998764832476e-01 + w * (-1.11111104054623557880e-01 + w * (-7.69187620504482999495e-02 +
                    w * (-5.83357013379057348645e-02 + w * -3.65315727442169155270e-02))));
        double result = id < 0
            ? ax - ax * (s1 + s2)
            : AtanHi[id] - ((ax * (s1 + s2) - AtanLo[id]) - ax);
        return negative ? -result : result;
    }

    public static double Atan2(double y, double x)
    {
        if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
        if (x == 0)
        {
            if (y == 0) return 0;
            return y > 0 ? HalfPi : -HalfPi;
        }
        double a = Atan(y / x);
        if (x > 0) return a;
        return y >= 0 ? a + Pi : a - Pi;
    }

    /// <summary>Wraps an angle into [-π, π).</summary>
    public static double WrapAngle(double a) => a - TwoPi * Math.Floor((a + Pi) / TwoPi);
}
