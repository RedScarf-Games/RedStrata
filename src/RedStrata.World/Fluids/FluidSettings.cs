using System.Collections.Generic;
using RedStrata.World;

namespace RedStrata.World.Fluids;

/// <summary>Per-material flow behaviour.</summary>
/// <param name="TicksPerStep">Ticks between flow steps of one cell (1..64).</param>
/// <param name="MaxSpread">Search radius in cells for the nearest drop when choosing spread directions (1..7).</param>
/// <param name="InfiniteSources">When true, an air cell between two sources of the same material becomes a source.</param>
public readonly record struct FluidSettings(int TicksPerStep, int MaxSpread, bool InfiniteSources)
{
    /// <summary>Settings used for materials without an explicit entry.</summary>
    public static readonly FluidSettings Default = new(4, 7, false);
}

/// <summary>Maps fluid materials to their <see cref="FluidSettings"/>. Instance state only.</summary>
public sealed class FluidRules
{
    private readonly Dictionary<ushort, FluidSettings> _map = new();

    /// <summary>Sets the rules for a material. Values are clamped to their valid ranges.</summary>
    public void Set(MaterialId material, FluidSettings settings)
    {
        int ticks = settings.TicksPerStep < 1 ? 1 : (settings.TicksPerStep > 64 ? 64 : settings.TicksPerStep);
        int spread = settings.MaxSpread < 1 ? 1 : (settings.MaxSpread > 7 ? 7 : settings.MaxSpread);
        _map[material.Value] = new FluidSettings(ticks, spread, settings.InfiniteSources);
    }

    /// <summary>Returns the rules for a material, or <see cref="FluidSettings.Default"/>.</summary>
    public FluidSettings Get(MaterialId material) =>
        _map.TryGetValue(material.Value, out FluidSettings s) ? s : FluidSettings.Default;
}
