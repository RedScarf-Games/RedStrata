using System;
using RedStrata.Core.Determinism;

namespace Delve.Game.Generation;

/// <summary>Spaghetti tunnels, deep caverns and occasional surface openings.</summary>
public static class DelveCaves
{
    /// <summary>Lowest cell that natural caves may carve; everything below is the bedrock floor zone.</summary>
    public const int MinCarveY = -58;

    private const ulong TunnelSaltA = 0xCA7E5A11A0000001UL;
    private const ulong TunnelSaltB = 0xCA7E5A11B0000002UL;
    private const ulong CavernSalt = 0xCA7E5A11C0000003UL;
    private const ulong OpeningSalt = 0xCA7E5A11D0000004UL;
    private const double TunnelWidth = 0.055;
    private const double CavernThreshold = 0.42;
    private const int CavernMaxY = 20;
    private const int MinDepth = 5;
    private const int SpawnPad = 5;
    private const int SpawnShaftDepth = 12;

    /// <summary>True when the natural cave systems remove the stone at this cell. <paramref name="ground"/> is the ground height of the column.</summary>
    public static bool IsCarved(ulong seed, int x, int y, int z, int ground) => new Column(seed, x, z, ground).IsCarved(y);

    /// <summary>The caves of one column. Asking for many cells of it costs much less than <see cref="DelveCaves.IsCarved"/>.</summary>
    internal struct Column
    {
        private readonly int _ground;
        private readonly bool _isSpawn;
        private readonly bool _opening;
        private NoiseColumn _tunnelA;
        private NoiseColumn _tunnelB;
        private NoiseColumn _cavern;

        /// <summary>Prepares the column (x, z) whose topmost ground cell is <paramref name="ground"/>.</summary>
        public Column(ulong seed, int x, int z, int ground)
        {
            double fx = x * 0.03, fz = z * 0.03;
            _ground = ground;
            _isSpawn = FeatureGrid.NearOrigin(x, z, SpawnPad);
            _opening = Noise.Value2(seed ^ OpeningSalt, x / 20.0, z / 20.0) > 0.6;
            _tunnelA = new NoiseColumn(seed ^ TunnelSaltA, fx, fz);
            _tunnelB = new NoiseColumn(seed ^ TunnelSaltB, fx + 31.7, fz + 53.1);
            _cavern = new NoiseColumn(seed ^ CavernSalt, x * 0.022, z * 0.022);
        }

        /// <summary>True when the caves remove the stone at height <paramref name="y"/>.</summary>
        public bool IsCarved(int y)
        {
            int depth = _ground - y;
            if (y < MinCarveY || depth < 0 || (_isSpawn && depth <= SpawnShaftDepth))
            {
                return false;
            }

            // Near the surface only tunnels may break through, and only inside rare opening zones.
            if (depth < MinDepth && !_opening)
            {
                return false;
            }

            double fy = y * 0.045;
            double a = _tunnelA.At(fy);
            if (Math.Abs(a) < TunnelWidth)
            {
                double b = _tunnelB.At(fy + 11.3);
                if (a * a + b * b < TunnelWidth * TunnelWidth)
                {
                    return true;
                }
            }

            return y < CavernMaxY && depth >= 8 && _cavern.At(y * 0.04) > CavernThreshold;
        }
    }
}
