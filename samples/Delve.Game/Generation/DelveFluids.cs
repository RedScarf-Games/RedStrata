using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace Delve.Game.Generation;

/// <summary>Role of a cell within an underground pool grotto.</summary>
public enum PoolPart : byte
{
    /// <summary>Not part of a pool.</summary>
    None,
    /// <summary>Solid floor under the fluid; caves must not carve it.</summary>
    Floor,
    /// <summary>One cell of water.</summary>
    Water,
    /// <summary>One cell of lava.</summary>
    Lava,
    /// <summary>Air above the fluid.</summary>
    Air,
}

/// <summary>
/// Small underground pools: water above y = -20, lava below. The engine's base-field fluid layer only fills cells
/// above the terrain surface, so pools are emitted as fluid-flagged terrain materials (water and lava blocks).
/// </summary>
public static class DelveFluids
{
    private const ulong PoolSalt = 0x9001F1A1D5000001UL;
    private const int GridSize = 32;
    private const int Margin = 6;
    private const int HeartClearance = 20;

    /// <summary>Lowest level of a lava pool surface.</summary>
    public const int LavaMinLevel = -56;
    /// <summary>Highest level of a lava pool surface.</summary>
    public const int LavaMaxLevel = -24;
    /// <summary>Lowest level of a water pool surface.</summary>
    public const int WaterMinLevel = -14;
    /// <summary>Highest level of a water pool surface.</summary>
    public const int WaterMaxLevel = 45;

    /// <summary>Returns the role of cell (x, y, z) in the pool grotto of its grid cell, if any.</summary>
    public static PoolPart PartAt(ulong seed, int x, int y, int z) => new Column(seed, x, z).PartAt(y);

    /// <summary>The pool of one column, if it has one.</summary>
    internal readonly struct Column
    {
        private readonly bool _exists;
        private readonly bool _lava;
        private readonly int _level;

        /// <summary>Finds the pool that reaches the column (x, z).</summary>
        public Column(ulong seed, int x, int z)
        {
            int cx = MathX.FloorDiv(x, GridSize);
            int cz = MathX.FloorDiv(z, GridSize);
            if (!FeatureGrid.TryPoint(seed, PoolSalt, GridSize, Margin, cx, cz, 2, out int px, out int pz, out ulong h))
            {
                return;
            }
            ulong h2 = Hash64.Finalize(h + 0x1234ABCDUL);
            int radius = 2 + Hash64.Below(h2, 2);
            int dx = x - px;
            int dz = z - pz;
            if (dx * dx + dz * dz > radius * radius + 1 || FeatureGrid.NearOrigin(px, pz, 12))
            {
                return;
            }
            Int3 heart = DelveFeatures.EmberHeartPosition(seed);
            if (System.Math.Abs(px - heart.X) < HeartClearance && System.Math.Abs(pz - heart.Z) < HeartClearance)
            {
                return;
            }

            ulong h3 = Hash64.Finalize(h2 + 0x77UL);
            ulong h4 = Hash64.Finalize(h3 + 0x99UL);
            _exists = true;
            _lava = Hash64.Below(h3, 2) == 0;
            _level = _lava
                ? LavaMinLevel + Hash64.Below(h4, LavaMaxLevel - LavaMinLevel + 1)
                : WaterMinLevel + Hash64.Below(h4, WaterMaxLevel - WaterMinLevel + 1);
        }

        /// <summary>Role of the cell at height <paramref name="y"/>.</summary>
        public PoolPart PartAt(int y) => !_exists ? PoolPart.None : (y - _level) switch
        {
            -2 => PoolPart.Floor,
            -1 => _lava ? PoolPart.Lava : PoolPart.Water,
            0 or 1 or 2 => PoolPart.Air,
            _ => PoolPart.None,
        };
    }
}
