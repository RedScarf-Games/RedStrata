using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Generation;

namespace Delve.Game.Generation;

/// <summary>Role of a cell in the Ember Heart chamber.</summary>
public enum HeartPart : byte
{
    /// <summary>Not part of the chamber.</summary>
    None,
    /// <summary>Open chamber air.</summary>
    Air,
    /// <summary>The Ember Heart block itself.</summary>
    Heart,
    /// <summary>Basalt pedestal under the heart.</summary>
    Pedestal,
    /// <summary>Ember ore in the chamber wall.</summary>
    Ore,
    /// <summary>Lava on the chamber floor.</summary>
    Lava,
}

/// <summary>Trees, berry bushes and the Ember Heart chamber.</summary>
public static class DelveFeatures
{
    /// <summary>Height of the Ember Heart block.</summary>
    public const int HeartY = -58;

    private const ulong TreeSalt = 0x7EEE000000000001UL;
    private const ulong BushSalt = 0xB05E000000000002UL;
    private const ulong HeartSalt = 0x4EA27C0DE0000003UL;
    private const ulong RingSalt = 0x41C6000000000004UL;
    private const int TreeGrid = 8;
    private const int TreeChance = 4;
    private const int BushGrid = 5;
    private const int BushChance = 5;
    private const int MinFeatureGround = 62;
    private const int SpawnClear = 10;

    /// <summary>The single Ember Heart block position of a world, within 64 blocks of the origin.</summary>
    public static Int3 EmberHeartPosition(ulong seed)
    {
        int x = Hash64.Below(Hash64.Mix(seed ^ HeartSalt, 1), 129) - 64;
        int z = Hash64.Below(Hash64.Mix(seed ^ HeartSalt, 2), 129) - 64;
        return new Int3(x, HeartY, z);
    }

    /// <summary>Classifies a cell relative to the Ember Heart chamber at <paramref name="heart"/>.</summary>
    public static HeartPart HeartPartAt(ulong seed, Int3 heart, int x, int y, int z)
    {
        int dx = x - heart.X;
        int dz = z - heart.Z;
        int dy = y - heart.Y;
        if (dx < -8 || dx > 8 || dz < -8 || dz > 8 || dy < -5 || dy > 5)
        {
            return HeartPart.None;
        }
        int d2 = dx * dx + dz * dz;
        if (d2 <= 1 && dy <= 0)
        {
            if (dy == 0)
            {
                return d2 == 0 ? HeartPart.Heart : HeartPart.Air;
            }
            return HeartPart.Pedestal;
        }
        double e = d2 / 36.0 + dy * dy / 16.0;
        if (e <= 1.0)
        {
            return dy == -3 && d2 >= 7 && d2 <= 15 ? HeartPart.Lava : HeartPart.Air;
        }
        if (e <= 1.35 && Hash64.Below(Hash64.Mix3(seed ^ RingSalt, x, y, z), 100) < 55)
        {
            return HeartPart.Ore;
        }
        return HeartPart.None;
    }

    /// <summary>
    /// Highest cell occupied by a tree or bush in the column (x, z), or <paramref name="ground"/> when none.
    /// Used to raise the column surface so the material stage is consulted for those cells.
    /// </summary>
    public static int ColumnTop(ulong seed, int x, int z, int ground)
    {
        int top = ground;
        int cx1 = MathX.FloorDiv(x + 2, TreeGrid);
        int cz1 = MathX.FloorDiv(z + 2, TreeGrid);
        for (int cx = MathX.FloorDiv(x - 2, TreeGrid); cx <= cx1; cx++)
        for (int cz = MathX.FloorDiv(z - 2, TreeGrid); cz <= cz1; cz++)
        {
            if (!TryTree(seed, cx, cz, x, z, out int dx, out int dz, out int treeGround, out int height))
            {
                continue;
            }
            int d2 = dx * dx + dz * dz;
            int t = d2 == 0 ? treeGround + height + 2 : d2 <= 2 ? treeGround + height + 1 : treeGround + height;
            if (t > top)
            {
                top = t;
            }
        }
        if (HasBush(seed, x, z, ground) && ground + 1 > top)
        {
            top = ground + 1;
        }
        return top;
    }

    /// <summary>Block of a tree or bush at a cell above the ground, or <see cref="BlockKind.Air"/>.</summary>
    public static BlockKind AboveGround(ulong seed, int x, int y, int z, int ground)
    {
        bool leaves = false;
        int cx1 = MathX.FloorDiv(x + 2, TreeGrid);
        int cz1 = MathX.FloorDiv(z + 2, TreeGrid);
        for (int cx = MathX.FloorDiv(x - 2, TreeGrid); cx <= cx1; cx++)
        for (int cz = MathX.FloorDiv(z - 2, TreeGrid); cz <= cz1; cz++)
        {
            if (!TryTree(seed, cx, cz, x, z, out int dx, out int dz, out int treeGround, out int height))
            {
                continue;
            }
            int d2 = dx * dx + dz * dz;
            int dy = y - (treeGround + height);
            if (d2 == 0 && dy <= 0 && y > treeGround)
            {
                return BlockKind.Log;
            }
            if (dy >= -1 && dy <= 2 && d2 <= (dy <= 0 ? 5 : dy == 1 ? 2 : 0))
            {
                leaves = true;
            }
        }
        if (leaves)
        {
            return BlockKind.Leaves;
        }
        return y == ground + 1 && HasBush(seed, x, z, ground) ? BlockKind.BerryBush : BlockKind.Air;
    }

    private static bool HasBush(ulong seed, int x, int z, int ground)
    {
        if (ground < MinFeatureGround || FeatureGrid.NearOrigin(x, z, SpawnClear))
        {
            return false;
        }
        return FeatureGrid.TryPoint(seed, BushSalt, BushGrid, 0, MathX.FloorDiv(x, BushGrid), MathX.FloorDiv(z, BushGrid),
                   BushChance, out int px, out int pz, out _)
               && px == x && pz == z;
    }

    /// <summary>Resolves the tree of grid cell (cx, cz) if it exists and reaches column (x, z).</summary>
    private static bool TryTree(ulong seed, int cx, int cz, int x, int z, out int dx, out int dz, out int treeGround, out int height)
    {
        dx = 0;
        dz = 0;
        treeGround = 0;
        height = 0;
        if (!FeatureGrid.TryPoint(seed, TreeSalt, TreeGrid, 0, cx, cz, TreeChance, out int px, out int pz, out ulong h))
        {
            return false;
        }
        dx = x - px;
        dz = z - pz;
        if (dx < -2 || dx > 2 || dz < -2 || dz > 2 || FeatureGrid.NearOrigin(px, pz, SpawnClear))
        {
            return false;
        }
        treeGround = DelveHillsStage.GroundFloor(seed, px, pz);
        if (treeGround < MinFeatureGround)
        {
            return false;
        }
        height = 4 + Hash64.Below(Hash64.Finalize(h + 0x5151UL), 3);
        return true;
    }
}

/// <summary>Raises the column surface over trees and bushes so the material stage can place them.</summary>
public sealed class DelveFeatureColumnStage : IColumnStage
{
    private readonly ulong _seed;

    /// <summary>Creates the stage for a world seed.</summary>
    public DelveFeatureColumnStage(ulong seed) => _seed = seed;

    /// <inheritdoc />
    public string Name => "delve:features";
    /// <inheritdoc />
    public int Radius => 2;
    /// <inheritdoc />
    public string[] Requires => ["delve:hills"];

    /// <inheritdoc />
    public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
    {
        int ground = sample.Biome;
        int top = DelveFeatures.ColumnTop(_seed, x, z, ground);
        if (top > ground)
        {
            sample.Surface = Fixed.FromMetres(top + 1);
        }
    }
}
