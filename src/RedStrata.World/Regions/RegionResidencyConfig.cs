using System;

namespace RedStrata.World.Regions;

/// <summary>
/// Budgets and interest shape for <see cref="RegionResidency"/>. Times are in nanoseconds.
/// Interest is a square of half-size <see cref="HalfExtent"/> plus <see cref="Margin"/> metres around each viewer.
/// </summary>
public sealed class RegionResidencyConfig
{
    public RegionResidencyConfig(
        int maxResident,
        long idleNanos,
        long maxPinNanos,
        double halfExtent,
        double margin,
        double prefetchNear,
        double prefetchFar,
        int maxAttach,
        int maxHeavyAttach,
        long heavyBytes,
        int maxDetach,
        int regionLimit = int.MaxValue)
    {
        if (maxResident < 1) throw new ArgumentOutOfRangeException(nameof(maxResident), "maxResident must be >= 1.");
        if (idleNanos < 0) throw new ArgumentOutOfRangeException(nameof(idleNanos), "idleNanos must be >= 0.");
        if (maxPinNanos < 0) throw new ArgumentOutOfRangeException(nameof(maxPinNanos), "maxPinNanos must be >= 0.");
        if (!(halfExtent > 0)) throw new ArgumentOutOfRangeException(nameof(halfExtent), "halfExtent must be > 0.");
        if (!(margin >= 0)) throw new ArgumentOutOfRangeException(nameof(margin), "margin must be >= 0.");
        if (!(prefetchNear >= 0)) throw new ArgumentOutOfRangeException(nameof(prefetchNear), "prefetchNear must be >= 0.");
        if (!(prefetchFar >= 0)) throw new ArgumentOutOfRangeException(nameof(prefetchFar), "prefetchFar must be >= 0.");
        if (maxAttach < 1) throw new ArgumentOutOfRangeException(nameof(maxAttach), "maxAttach must be >= 1.");
        if (maxHeavyAttach < 1) throw new ArgumentOutOfRangeException(nameof(maxHeavyAttach), "maxHeavyAttach must be >= 1.");
        if (heavyBytes < 1) throw new ArgumentOutOfRangeException(nameof(heavyBytes), "heavyBytes must be >= 1.");
        if (maxDetach < 1) throw new ArgumentOutOfRangeException(nameof(maxDetach), "maxDetach must be >= 1.");
        if (regionLimit < 0) throw new ArgumentOutOfRangeException(nameof(regionLimit), "regionLimit must be >= 0.");
        MaxResident = maxResident;
        IdleNanos = idleNanos;
        MaxPinNanos = maxPinNanos;
        HalfExtent = halfExtent;
        Margin = margin;
        PrefetchNear = prefetchNear;
        PrefetchFar = prefetchFar;
        MaxAttach = maxAttach;
        MaxHeavyAttach = maxHeavyAttach;
        HeavyBytes = heavyBytes;
        MaxDetach = maxDetach;
        RegionLimit = regionLimit;
    }

    /// <summary>Maximum regions held in memory (any state except FAILED).</summary>
    public int MaxResident { get; }
    /// <summary>Time without interest or pin before an unpinned region becomes an unload candidate.</summary>
    public long IdleNanos { get; }
    /// <summary>Continuous pin time after which a pin stops keeping its region wanted.</summary>
    public long MaxPinNanos { get; }
    /// <summary>Interest square half-size in metres.</summary>
    public double HalfExtent { get; }
    /// <summary>Extra interest margin in metres.</summary>
    public double Margin { get; }
    /// <summary>Seconds ahead of a moving viewer for the near prefetch point.</summary>
    public double PrefetchNear { get; }
    /// <summary>Seconds ahead of a moving viewer for the far prefetch point.</summary>
    public double PrefetchFar { get; }
    /// <summary>Attaches per tick.</summary>
    public int MaxAttach { get; }
    /// <summary>Attaches per tick for regions larger than <see cref="HeavyBytes"/>.</summary>
    public int MaxHeavyAttach { get; }
    /// <summary>Byte size above which a loaded region counts as heavy.</summary>
    public long HeavyBytes { get; }
    /// <summary>Detaches (clean releases or writeback starts) per tick.</summary>
    public int MaxDetach { get; }
    /// <summary>Region coordinates are clamped to |x|,|z| &lt;= RegionLimit.</summary>
    public int RegionLimit { get; }

    /// <summary>Default budgets: 4096 resident, 60 s idle, 120 s pin cap, 120 m interest plus 32 m margin.</summary>
    public static RegionResidencyConfig Standard() =>
        new(4096, 60_000_000_000L, 120_000_000_000L, 120, 32, 2, 5, 4, 1, 1 << 20, 8);
}
