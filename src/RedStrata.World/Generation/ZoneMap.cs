using System;
using System.Text;
using RedStrata.World;

namespace RedStrata.World.Generation;

/// <summary>An inclusive rectangle routed to a child field. Use int.MinValue / int.MaxValue for open sides.</summary>
public readonly record struct ZoneRect(int MinX, int MaxX, int MinZ, int MaxZ, IBaseField Field)
{
    public static ZoneRect Band(int minZ, int maxZ, IBaseField field) => new(int.MinValue, int.MaxValue, minZ, maxZ, field);

    public bool Contains(int x, int z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
}

/// <summary>
/// Routes each column to one of several child fields by rectangle or horizontal band. The first matching zone
/// wins; otherwise the fallback applies. Immutable and thread-safe. Its key combines the child keys.
/// </summary>
public sealed class ZoneMap : IBaseField
{
    private readonly ZoneRect[] _zones;
    private readonly IBaseField _fallback;

    public ZoneMap(IBaseField fallback, params ZoneRect[] zones)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(zones);
        _fallback = fallback;
        _zones = new ZoneRect[zones.Length];
        var sb = new StringBuilder();
        sb.Append("zone-map[");
        for (int i = 0; i < zones.Length; i++)
        {
            ZoneRect z = zones[i];
            if (z.Field is null) throw new ArgumentException("Zone " + i + " has no field.", nameof(zones));
            if (z.MinX > z.MaxX || z.MinZ > z.MaxZ) throw new ArgumentException("Zone " + i + " is empty.", nameof(zones));
            _zones[i] = z;
            sb.Append(z.Field.Key.ToString()).Append(',');
        }
        sb.Append("default=").Append(fallback.Key.ToString()).Append(']');
        Key = new GeneratorKey(sb.ToString(), 1);
    }

    public GeneratorKey Key { get; }

    /// <summary>The field that owns column (x, z).</summary>
    public IBaseField Route(int x, int z)
    {
        for (int i = 0; i < _zones.Length; i++)
        {
            if (_zones[i].Contains(x, z)) return _zones[i].Field;
        }
        return _fallback;
    }

    public void SampleColumn(int x, int z, ref ColumnSample sample) => Route(x, z).SampleColumn(x, z, ref sample);

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => Route(x, z).MaterialAt(x, y, z, in sample);

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => Route(x, z).FluidAt(x, y, z, in sample);
}
