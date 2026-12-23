using System;
using System.Runtime.CompilerServices;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace Delve.Game.Generation;

/// <summary>
/// <see cref="Noise.Gradient3"/> along one vertical line. It gives the same values to the last bit, but keeps what the cells of a column share:
/// the hashes and gradients of the lattice, which change only every 1 / frequency cells. A mutable value: pass it by reference.
/// </summary>
internal struct NoiseColumn
{
    /// <summary>The gradient at a corner of the lattice: Flat + Slope * dy.</summary>
    private readonly struct Corner
    {
        public readonly double Flat, Slope;

        /// <summary>One of the twelve gradients of <see cref="Noise.Gradient3"/>, in the same order.</summary>
        public Corner(ulong column, int iy, double x, double z)
        {
            int kind = Hash64.Below(Hash64.Finalize(column ^ ((ulong)(uint)iy * SplitY)), 12);
            Flat = kind switch
            {
                0 or 2 => x,
                1 or 3 => -x,
                4 => x + z,
                5 => -x + z,
                6 => x - z,
                7 => -x - z,
                8 or 9 => z,
                _ => -z,
            };
            Slope = kind switch
            {
                0 or 1 or 8 or 10 => 1,
                2 or 3 or 9 or 11 => -1,
                _ => 0,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double At(double dy) => Flat + (Slope * dy);
    }

    private const ulong SplitY = 0xE703_7ED1_A0B4_28DBUL; // of Hash64.Mix3

    private readonly ulong _h00, _h10, _h01, _h11;
    private readonly double _dx, _dz, _u, _w;
    private int _iy;
    private bool _hasCell;
    private Corner _c000, _c100, _c010, _c110, _c001, _c101, _c011, _c111; // x, y, z

    /// <summary>The line at (<paramref name="x"/>, <paramref name="z"/>) in lattice coordinates.</summary>
    public NoiseColumn(ulong seed, double x, double z)
    {
        double fx = Math.Floor(x), fz = Math.Floor(z);
        int ix = (int)fx, iz = (int)fz;
        _dx = x - fx;
        _dz = z - fz;
        _u = MathX.Fade(_dx);
        _w = MathX.Fade(_dz);
        _h00 = Hash64.Mix2(seed, ix, iz);
        _h10 = Hash64.Mix2(seed, ix + 1, iz);
        _h01 = Hash64.Mix2(seed, ix, iz + 1);
        _h11 = Hash64.Mix2(seed, ix + 1, iz + 1);
    }

    /// <summary>The noise at height <paramref name="y"/> in lattice coordinates.</summary>
    public double At(double y)
    {
        double fy = Math.Floor(y);
        int iy = (int)fy;
        if (!_hasCell || iy != _iy)
        {
            Enter(iy);
        }

        double low = y - fy, high = low - 1, v = MathX.Fade(low);
        double x00 = MathX.Lerp(_c000.At(low), _c100.At(low), _u), x10 = MathX.Lerp(_c010.At(high), _c110.At(high), _u);
        double x01 = MathX.Lerp(_c001.At(low), _c101.At(low), _u), x11 = MathX.Lerp(_c011.At(high), _c111.At(high), _u);
        return MathX.Lerp(MathX.Lerp(x00, x10, v), MathX.Lerp(x01, x11, v), _w);
    }

    private void Enter(int iy)
    {
        _iy = iy;
        _hasCell = true;
        double right = _dx - 1, back = _dz - 1;
        _c000 = new Corner(_h00, iy, _dx, _dz);
        _c100 = new Corner(_h10, iy, right, _dz);
        _c010 = new Corner(_h00, iy + 1, _dx, _dz);
        _c110 = new Corner(_h10, iy + 1, right, _dz);
        _c001 = new Corner(_h01, iy, _dx, back);
        _c101 = new Corner(_h11, iy, right, back);
        _c011 = new Corner(_h01, iy + 1, _dx, back);
        _c111 = new Corner(_h11, iy + 1, right, back);
    }
}
