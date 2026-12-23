using RedStrata.Core.Determinism;

namespace Delve.Game.Generation;

/// <summary>
/// Chunk-order independent feature placement: the plane is cut into square grid cells and every grid cell
/// owns at most one feature point derived only from the world seed, a salt and the cell coordinates.
/// A generated cell asks every grid cell whose feature can reach it, so features crossing chunk borders are
/// produced identically from both sides.
/// </summary>
public static class FeatureGrid
{
    private const ulong SplitX = 0x9E3779B97F4A7C15UL;
    private const ulong SplitZ = 0xC2B2AE3D27D4EB4FUL;

    /// <summary>
    /// Looks up the feature point of grid cell (<paramref name="cx"/>, <paramref name="cz"/>).
    /// The point lies at least <paramref name="margin"/> cells inside the grid cell. One cell in
    /// <paramref name="chance"/> holds a point.
    /// </summary>
    public static bool TryPoint(ulong seed, ulong salt, int size, int margin, int cx, int cz, int chance,
        out int px, out int pz, out ulong hash)
    {
        hash = Hash64.Mix2(seed ^ salt, cx, cz);
        px = 0;
        pz = 0;
        if (Hash64.Below(hash, chance) != 0)
        {
            return false;
        }
        int span = size - 2 * margin;
        px = cx * size + margin + Hash64.Below(Hash64.Finalize(hash ^ SplitX), span);
        pz = cz * size + margin + Hash64.Below(Hash64.Finalize(hash ^ SplitZ), span);
        return true;
    }

    /// <summary>True when (x, z) lies within <paramref name="pad"/> cells of the world origin (the spawn column).</summary>
    public static bool NearOrigin(int x, int z, int pad) => x >= -pad && x <= pad && z >= -pad && z <= pad;
}
