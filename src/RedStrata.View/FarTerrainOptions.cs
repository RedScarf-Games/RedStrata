using System;
using RedStrata.Core.Diagnostics;

namespace RedStrata.View;

/// <summary>Settings of <see cref="FarTerrain"/>.</summary>
public sealed record FarTerrainOptions
{
    /// <summary>Metres from the focus to the end of the land, 256 to 16384.</summary>
    public double Radius { get; init; } = 4096;

    /// <summary>
    /// How fine the land is, 1 to 4. A tile, which has 32 x 32 quads, is at most as wide as its distance divided by this. The number of
    /// tiles grows with the square: a radius of 4096 m needs about 160 tiles at 1.25, 230 at 1.5 and 330 at 2. A tile takes about 72 KB on
    /// the graphics card and 100 KB of ordinary memory.
    /// </summary>
    public double Detail { get; init; } = 1.25;

    /// <summary>
    /// Time per update, in milliseconds. Workers make the tiles, and the main thread uploads as many as fit, but at least one in two updates.
    /// Only tiles without which the land would have a hole are always made and uploaded at once. That happens when the near land leaves a
    /// place without notice: after a jump, or with a <see cref="WorldViewOptions.UnloadMargin"/> of 0.
    /// </summary>
    public double UpdateMs { get; init; } = 1;

    /// <summary>Bytes per update for uploads, under the same conditions as <see cref="UpdateMs"/>. A tile has about 72 KB.</summary>
    public int UploadBytes { get; init; } = 512 * 1024;

    /// <summary>Gets failed samples.</summary>
    public Logger? Logger { get; init; }

    internal void Validate()
    {
        Check(Radius is >= 256 and <= 16384, nameof(Radius), "256 to 16384");
        Check(Detail is >= 1 and <= 4, nameof(Detail), "1 to 4");
        Check(UpdateMs >= 0 && double.IsFinite(UpdateMs), nameof(UpdateMs), "finite and not negative");
        Check(UploadBytes >= 0, nameof(UploadBytes), "not negative");
    }

    private static void Check(bool good, string name, string range)
    {
        if (!good)
        {
            throw new ArgumentOutOfRangeException(name, $"FarTerrainOptions.{name} must be {range}.");
        }
    }
}
