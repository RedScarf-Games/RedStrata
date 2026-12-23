using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace Delve.Game.Generation;

/// <summary>Clustered ore veins and gravel pockets, placed from hashed blob centres on a coarse 3D grid.</summary>
public static class DelveOres
{
    private const ulong NeighbourSalt = 0x0DE5EED5A1B2C3D4UL;
    private const ulong Spread = 0x9E3779B97F4A7C15UL;

    private readonly struct Spec(BlockKind kind, ulong salt, int minY, int maxY, int size, int chance, int reach, bool pocket)
    {
        public readonly BlockKind Kind = kind;
        public readonly ulong Salt = salt;
        public readonly int MinY = minY;
        public readonly int MaxY = maxY;
        public readonly int Size = size;
        public readonly int Chance = chance;
        public readonly int Reach = reach;
        public readonly bool Pocket = pocket;
    }

    // First match wins, so rarer and deeper ores come first.
    private static readonly Spec[] Specs =
    [
        new Spec(BlockKind.EmberOre, 0x0E3B3E0000000001UL, EmberMinY, EmberMaxY, 6, 10, 1, false),
        new Spec(BlockKind.IronOre, 0x1204000000000002UL, IronMinY, IronMaxY, 6, 6, 1, false),
        new Spec(BlockKind.CopperOre, 0xC099E40000000003UL, CopperMinY, CopperMaxY, 6, 6, 1, false),
        new Spec(BlockKind.CoalOre, 0xC0A1000000000004UL, CoalMinY, CoalMaxY, 6, 4, 1, false),
        new Spec(BlockKind.Gravel, 0x62A7E10000000005UL, -50, 60, 8, 9, 4, true),
    ];

    /// <summary>Lowest cell of coal veins.</summary>
    public const int CoalMinY = 0;
    /// <summary>Highest cell of coal veins.</summary>
    public const int CoalMaxY = 80;
    /// <summary>Lowest cell of copper veins.</summary>
    public const int CopperMinY = -20;
    /// <summary>Highest cell of copper veins.</summary>
    public const int CopperMaxY = 50;
    /// <summary>Lowest cell of iron veins.</summary>
    public const int IronMinY = -50;
    /// <summary>Highest cell of iron veins.</summary>
    public const int IronMaxY = 10;
    /// <summary>Lowest cell of ember ore veins.</summary>
    public const int EmberMinY = -64;
    /// <summary>Highest cell of ember ore veins.</summary>
    public const int EmberMaxY = -30;

    /// <summary>
    /// Writes the ore or gravel of the cells of a column that would be stone. The cell of <paramref name="veins"/>[i] is
    /// (<paramref name="x"/>, <paramref name="minY"/> + i, <paramref name="z"/>); cells of plain stone stay <see cref="BlockKind.Air"/>.
    /// </summary>
    public static void FillColumn(ulong seed, int x, int z, int minY, Span<BlockKind> veins)
    {
        veins.Fill(BlockKind.Air);
        foreach (ref readonly Spec s in Specs.AsSpan())
        {
            int bottom = Math.Max(s.MinY, minY), top = Math.Min(s.MaxY, minY + veins.Length - 1);
            if (bottom > top)
            {
                continue;
            }

            int size = s.Size, r = s.Reach;
            int x1 = MathX.FloorDiv(x + r, size), z1 = MathX.FloorDiv(z + r, size);
            int y0 = MathX.FloorDiv(bottom - r, size), y1 = MathX.FloorDiv(top + r, size);
            for (int cx = MathX.FloorDiv(x - r, size); cx <= x1; cx++)
            for (int cz = MathX.FloorDiv(z - r, size); cz <= z1; cz++)
            for (int cy = y0; cy <= y1; cy++)
            {
                ulong h = Hash64.Mix3(seed ^ s.Salt, cx, cy, cz);
                if (Hash64.Below(h, s.Chance) != 0)
                {
                    continue;
                }

                int dx = x - (cx * size + Hash64.Below(Hash64.Finalize(h + Spread), size));
                int dz = z - (cz * size + Hash64.Below(Hash64.Finalize(h ^ 0x3333333333333333UL), size));
                int flat = dx * dx + dz * dz;
                int reach2 = s.Pocket ? 6 + Hash64.Below(Hash64.Finalize(h ^ 0x4444444444444444UL), 10) : 1;
                if (flat > reach2)
                {
                    continue;
                }

                int py = cy * size + Hash64.Below(Hash64.Finalize(h ^ 0x2222222222222222UL), size);
                for (int y = Math.Max(py - r, bottom); y <= Math.Min(py + r, top); y++)
                {
                    int d2 = flat + (y - py) * (y - py);

                    // Veins have their centre and each of the six face neighbours with 70 percent: 1..7 cells, about 5.
                    if (d2 <= reach2 && veins[y - minY] == BlockKind.Air
                        && (s.Pocket || d2 == 0 || Hash64.Below(Hash64.Mix3(seed ^ s.Salt ^ NeighbourSalt, x, y, z), 10) < 7))
                    {
                        veins[y - minY] = s.Kind;
                    }
                }
            }
        }
    }
}
