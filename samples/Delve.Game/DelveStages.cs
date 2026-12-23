using System;
using System.Threading;
using Delve.Game.Generation;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Generation;

namespace Delve.Game;

/// <summary>
/// Rolling hills: sets the surface height near y=64. The ground height cell is also stored in
/// <see cref="ColumnSample.Biome"/> because later stages may raise the surface over trees. The surface is the top of the
/// highest ground cube: bodies would sink into a cube with a fractional surface, because the mesh draws whole cubes.
/// </summary>
public sealed class DelveHillsStage : IColumnStage
{
    private readonly ulong _seed;

    /// <summary>Creates the hills stage for a world seed.</summary>
    public DelveHillsStage(ulong seed) => _seed = seed;

    /// <inheritdoc />
    public string Name => "delve:hills";
    /// <inheritdoc />
    public int Radius => 0;
    /// <inheritdoc />
    public string[] Requires => Array.Empty<string>();

    /// <summary>Ground height of the natural terrain at (x, z).</summary>
    public static Fixed GroundHeight(ulong seed, int x, int z)
    {
        double n = Noise.Fbm2(seed ^ 0x48494C4CUL, x * 0.02, z * 0.02, 4);
        return Fixed.FromMetres(64.0 + n * 10.0);
    }

    /// <summary>Topmost solid ground cell of the natural terrain at (x, z).</summary>
    public static int GroundFloor(ulong seed, int x, int z) => GroundHeight(seed, x, z).FloorCell;

    /// <inheritdoc />
    public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
    {
        Fixed ground = GroundHeight(_seed, x, z);
        sample.Surface = Fixed.FromCells(ground.CeilCell);
        sample.Biome = (ushort)ground.FloorCell;
    }
}

/// <summary>
/// Strata, caves, ores, pools, the Ember Heart chamber and surface features. Cells above the ground are air
/// except trees and bushes.
/// </summary>
public sealed class DelveStrataStage : IMaterialStage
{
    private const ulong WobbleSalt = 0x57A7A0B0C0D0E0F1UL;
    private const ulong MushroomSalt = 0x3A5B100D5A5B1001UL;
    private const int SandLevel = 62;

    /// <summary>A power of two. Workers build different chunks at the same time, 256 columns each.</summary>
    private const int RecentColumns = 4096;

    private readonly ulong _seed;
    private readonly DelveMaterials _materials;
    private readonly Int3 _heart;
    private readonly RockColumn?[] _recent = new RockColumn?[RecentColumns];

    /// <summary>The ground of one column. Not changed any more once other threads can see it.</summary>
    private sealed class RockColumn(int x, int z, int ground, int minY)
    {
        public readonly int X = x, Z = z, Ground = ground, MinY = minY;

        /// <summary>From the cell above the bedrock to the ground.</summary>
        public readonly BlockKind[] Kinds = new BlockKind[Math.Max(0, ground - minY - 1)];
    }

    /// <summary>Creates the strata stage.</summary>
    public DelveStrataStage(ulong seed, DelveMaterials materials)
    {
        _seed = seed;
        _materials = materials;
        _heart = DelveFeatures.EmberHeartPosition(seed);
    }

    /// <inheritdoc />
    public string Name => "delve:strata";
    /// <inheritdoc />
    public int Radius => 0;

    /// <inheritdoc />
    public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
    {
        int minY = context.Layout.MinY;
        if (y <= minY + 1)
        {
            material = _materials.Bedrock;
            return true;
        }
        int ground = sample.Biome;
        if (y > ground)
        {
            return Claim(DelveFeatures.AboveGround(_seed, x, y, z, ground), out material);
        }

        return Claim(ColumnOf(x, z, ground, minY).Kinds[y - minY - 2], out material);
    }

    /// <summary>
    /// Kinds of the ground cells of a column. A caller asks for one cell after the other, and most of the work is the same for all of them.
    /// Two threads may replace each other's columns; that costs time, but never changes a result.
    /// </summary>
    private RockColumn ColumnOf(int x, int z, int ground, int minY)
    {
        ref RockColumn? slot = ref _recent[(int)(Hash64.Mix2(0, x, z) & (RecentColumns - 1))];
        RockColumn? column = Volatile.Read(ref slot);
        if (column is null || column.X != x || column.Z != z || column.Ground != ground || column.MinY != minY)
        {
            column = Build(x, z, ground, minY);
            Volatile.Write(ref slot, column);
        }

        return column;
    }

    private RockColumn Build(int x, int z, int ground, int minY)
    {
        var column = new RockColumn(x, z, ground, minY);
        BlockKind[] kinds = column.Kinds;
        var pool = new DelveFluids.Column(_seed, x, z);
        var caves = new DelveCaves.Column(_seed, x, z, ground);
        int bottom = minY + 2;
        DelveOres.FillColumn(_seed, x, z, bottom, kinds); // replaced below, cell by cell

        bool sandy = ground < SandLevel;
        int dirt = 3 + Hash64.Below(Hash64.Mix2(_seed, x, z), 2);

        // A smooth wobble of up to 3 cells on the lower boundaries.
        int wobble = Math.Clamp((int)Math.Floor(Noise.Value2(_seed ^ WobbleSalt, x / 9.0, z / 9.0) * 3.0 + 0.5), -3, 3);
        for (int i = 0; i < kinds.Length; i++)
        {
            int y = bottom + i, depth = ground - y;
            HeartPart heart = DelveFeatures.HeartPartAt(_seed, _heart, x, y, z);
            PoolPart part = heart == HeartPart.None && depth >= 6 ? pool.PartAt(y) : PoolPart.None;
            if (heart != HeartPart.None)
            {
                kinds[i] = heart switch
                {
                    HeartPart.Heart => BlockKind.EmberHeart,
                    HeartPart.Pedestal => BlockKind.Basalt,
                    HeartPart.Ore => BlockKind.EmberOre,
                    HeartPart.Lava => BlockKind.Lava,
                    _ => BlockKind.Air,
                };
            }
            else if (part is not (PoolPart.None or PoolPart.Floor))
            {
                kinds[i] = part switch
                {
                    PoolPart.Water => BlockKind.Water,
                    PoolPart.Lava => BlockKind.Lava,
                    _ => BlockKind.Air,
                };
            }
            else if (part != PoolPart.Floor && caves.IsCarved(y)) // the floor of a pool stays
            {
                kinds[i] = TryMushroom(x, y, z, ground, minY, out BlockKind mushroom) ? mushroom : BlockKind.Air;
            }
            else if (depth <= dirt)
            {
                kinds[i] = depth == 0 ? (sandy ? BlockKind.Sand : BlockKind.Grass) : sandy && depth <= 3 ? BlockKind.Sand : BlockKind.Dirt;
            }
            else if (kinds[i] == BlockKind.Air || (kinds[i] == BlockKind.EmberOre && !TouchesOpenCell(x, y, z, ground, minY)))
            {
                kinds[i] = depth < 20 + wobble ? BlockKind.Sandstone
                    : depth < 44 + wobble ? BlockKind.Limestone
                    : depth < 80 + wobble ? BlockKind.Slate
                    : BlockKind.Basalt;
            }
        }

        return column;
    }

    private bool Claim(BlockKind kind, out MaterialId material)
    {
        if (kind == BlockKind.Air)
        {
            material = MaterialId.Air;
            return false;
        }
        material = _materials.Material(kind);
        return true;
    }

    /// <summary>Mushrooms grow on the floors of caves: red ones in the shallows, glowing ones deep down.</summary>
    private bool TryMushroom(int x, int y, int z, int ground, int minY, out BlockKind kind)
    {
        kind = BlockKind.Air;
        if (Hash64.Below(Hash64.Mix3(_seed ^ MushroomSalt, x, y, z), 36) != 0 || y - 1 <= minY + 1)
        {
            return false;
        }
        int below = y - 1;
        if (DelveCaves.IsCarved(_seed, x, below, z, ground))
        {
            return false;
        }
        PoolPart pool = DelveFluids.PartAt(_seed, x, below, z);
        if (pool != PoolPart.None && pool != PoolPart.Floor)
        {
            return false;
        }
        HeartPart heart = DelveFeatures.HeartPartAt(_seed, _heart, x, below, z);
        if (heart != HeartPart.None && heart != HeartPart.Ore && heart != HeartPart.Pedestal)
        {
            return false;
        }
        kind = y < -20 ? BlockKind.GlowMushroom : BlockKind.RedMushroom;
        return true;
    }

    private bool TouchesOpenCell(int x, int y, int z, int ground, int minY)
    {
        return IsOpen(x + 1, y, z, ground, minY) || IsOpen(x - 1, y, z, ground, minY)
            || IsOpen(x, y + 1, z, ground, minY) || IsOpen(x, y - 1, z, ground, minY)
            || IsOpen(x, y, z + 1, ground, minY) || IsOpen(x, y, z - 1, ground, minY);
    }

    private bool IsOpen(int x, int y, int z, int ground, int minY)
    {
        if (y <= minY + 1)
        {
            return false;
        }
        HeartPart heart = DelveFeatures.HeartPartAt(_seed, _heart, x, y, z);
        if (heart != HeartPart.None)
        {
            return heart == HeartPart.Air || heart == HeartPart.Lava;
        }
        PoolPart pool = DelveFluids.PartAt(_seed, x, y, z);
        if (pool == PoolPart.Air || pool == PoolPart.Lava)
        {
            return true;
        }
        return pool != PoolPart.Floor && DelveCaves.IsCarved(_seed, x, y, z, ground);
    }
}
