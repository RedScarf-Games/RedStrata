using System;
using System.Runtime.CompilerServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Core.Determinism;

/// <summary>
/// Deterministic gradient and value noise. Lattice randomness comes from <see cref="Hash64"/>; interpolation uses
/// only + − × and floor, so samples are bit-identical across platforms and match on client and server.
/// Coordinates beyond ±2^31 lattice cells are not supported.
/// </summary>
public static class Noise
{
    /// <summary>2D gradient noise in roughly [-1, 1].</summary>
    public static double Gradient2(ulong seed, double x, double z)
    {
        double fx = Math.Floor(x), fz = Math.Floor(z);
        int ix = (int)fx, iz = (int)fz;
        double dx = x - fx, dz = z - fz;
        double u = MathX.Fade(dx), v = MathX.Fade(dz);

        double n00 = Grad2(Hash64.Mix2(seed, ix, iz), dx, dz);
        double n10 = Grad2(Hash64.Mix2(seed, ix + 1, iz), dx - 1, dz);
        double n01 = Grad2(Hash64.Mix2(seed, ix, iz + 1), dx, dz - 1);
        double n11 = Grad2(Hash64.Mix2(seed, ix + 1, iz + 1), dx - 1, dz - 1);
        double nx0 = MathX.Lerp(n00, n10, u);
        double nx1 = MathX.Lerp(n01, n11, u);
        return MathX.Lerp(nx0, nx1, v) * 1.4142135623730951;
    }

    /// <summary>3D gradient noise in roughly [-1, 1].</summary>
    public static double Gradient3(ulong seed, double x, double y, double z)
    {
        double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
        int ix = (int)fx, iy = (int)fy, iz = (int)fz;
        double dx = x - fx, dy = y - fy, dz = z - fz;
        double u = MathX.Fade(dx), v = MathX.Fade(dy), w = MathX.Fade(dz);

        double n000 = Grad3(Hash64.Mix3(seed, ix, iy, iz), dx, dy, dz);
        double n100 = Grad3(Hash64.Mix3(seed, ix + 1, iy, iz), dx - 1, dy, dz);
        double n010 = Grad3(Hash64.Mix3(seed, ix, iy + 1, iz), dx, dy - 1, dz);
        double n110 = Grad3(Hash64.Mix3(seed, ix + 1, iy + 1, iz), dx - 1, dy - 1, dz);
        double n001 = Grad3(Hash64.Mix3(seed, ix, iy, iz + 1), dx, dy, dz - 1);
        double n101 = Grad3(Hash64.Mix3(seed, ix + 1, iy, iz + 1), dx - 1, dy, dz - 1);
        double n011 = Grad3(Hash64.Mix3(seed, ix, iy + 1, iz + 1), dx, dy - 1, dz - 1);
        double n111 = Grad3(Hash64.Mix3(seed, ix + 1, iy + 1, iz + 1), dx - 1, dy - 1, dz - 1);

        double x00 = MathX.Lerp(n000, n100, u), x10 = MathX.Lerp(n010, n110, u);
        double x01 = MathX.Lerp(n001, n101, u), x11 = MathX.Lerp(n011, n111, u);
        return MathX.Lerp(MathX.Lerp(x00, x10, v), MathX.Lerp(x01, x11, v), w);
    }

    /// <summary>2D value noise in [-1, 1].</summary>
    public static double Value2(ulong seed, double x, double z)
    {
        double fx = Math.Floor(x), fz = Math.Floor(z);
        int ix = (int)fx, iz = (int)fz;
        double u = MathX.Fade(x - fx), v = MathX.Fade(z - fz);
        double a = Hash64.ToSigned(Hash64.Mix2(seed, ix, iz));
        double b = Hash64.ToSigned(Hash64.Mix2(seed, ix + 1, iz));
        double c = Hash64.ToSigned(Hash64.Mix2(seed, ix, iz + 1));
        double d = Hash64.ToSigned(Hash64.Mix2(seed, ix + 1, iz + 1));
        return MathX.Lerp(MathX.Lerp(a, b, u), MathX.Lerp(c, d, u), v);
    }

    /// <summary>Fractal sum of <see cref="Gradient2"/> octaves, normalized to roughly [-1, 1].</summary>
    public static double Fbm2(ulong seed, double x, double z, int octaves, double lacunarity = 2.0, double gain = 0.5)
    {
        double sum = 0, amplitude = 1, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += Gradient2(Hash64.Mix(seed, i), x, z) * amplitude;
            norm += amplitude;
            amplitude *= gain;
            x *= lacunarity;
            z *= lacunarity;
        }
        return sum / norm;
    }

    /// <summary>Fractal sum of <see cref="Gradient3"/> octaves, normalized to roughly [-1, 1].</summary>
    public static double Fbm3(ulong seed, double x, double y, double z, int octaves, double lacunarity = 2.0, double gain = 0.5)
    {
        double sum = 0, amplitude = 1, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += Gradient3(Hash64.Mix(seed, i), x, y, z) * amplitude;
            norm += amplitude;
            amplitude *= gain;
            x *= lacunarity;
            y *= lacunarity;
            z *= lacunarity;
        }
        return sum / norm;
    }

    /// <summary>Ridged multifractal (1 - |noise|) for mountain ridges, in [0, 1].</summary>
    public static double Ridged2(ulong seed, double x, double z, int octaves)
    {
        double sum = 0, amplitude = 0.5, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            double n = 1.0 - Math.Abs(Gradient2(Hash64.Mix(seed, i), x, z));
            sum += n * n * amplitude;
            norm += amplitude;
            amplitude *= 0.5;
            x *= 2;
            z *= 2;
        }
        return sum / norm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Grad2(ulong h, double x, double z) => (h >> 61) switch
    {
        0 => x + z,
        1 => x - z,
        2 => -x + z,
        3 => -x - z,
        4 => x,
        5 => -x,
        6 => z,
        _ => -z,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Grad3(ulong h, double x, double y, double z) => (Hash64.Below(h, 12)) switch
    {
        0 => x + y,
        1 => -x + y,
        2 => x - y,
        3 => -x - y,
        4 => x + z,
        5 => -x + z,
        6 => x - z,
        7 => -x - z,
        8 => y + z,
        9 => -y + z,
        10 => y - z,
        _ => -y - z,
    };
}
