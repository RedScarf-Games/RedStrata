using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Regions;

/// <summary>A region that becomes ACTIVE this update, with how many ticks it spent frozen.</summary>
public readonly record struct RegionWake(RegionPos Pos, long FrozenTicks);

/// <summary>
/// Settings for <see cref="RegionActivity"/>. Distances are in regions (Chebyshev).
/// <see cref="RegionLimit"/> bounds region coordinates to |x|,|z| &lt;= RegionLimit; regions outside are skipped.
/// <see cref="MaxPinnedActiveRegions"/> caps how many pinned regions may be ACTIVE at once.
/// Note: <c>new RegionActivityOptions()</c> yields all zeros (struct default); use <see cref="Standard"/>.
/// </summary>
public readonly record struct RegionActivityOptions(
    int WakeRadius = 1,
    int KeepRadius = 2,
    long FreezeTicks = 1200,
    int MaxWakeupsPerTick = 4,
    int RegionLimit = int.MaxValue,
    int MaxPinnedActiveRegions = int.MaxValue)
{
    /// <summary>The documented defaults (the parameterless struct constructor does not apply them).</summary>
    public static RegionActivityOptions Standard => new(1, 2, 1200, 4, int.MaxValue, int.MaxValue);
}

/// <summary>
/// Decides which resident regions simulate (ACTIVE) and which are FROZEN. Sources are viewers and pins.
/// Regions within WakeRadius of a source wake, nearest first, at most MaxWakeupsPerTick per update.
/// Active regions within KeepRadius of a source stay active; others freeze after FreezeTicks idle.
/// Deterministic: output does not depend on the order of the input spans.
/// </summary>
public sealed class RegionActivity
{
    private readonly RegionActivityOptions _options;
    private readonly Dictionary<RegionPos, long> _active = new();
    private readonly Dictionary<RegionPos, long> _frozenAt = new();
    private readonly List<RegionPos> _sources = new();
    private readonly List<RegionPos> _scratch = new();
    private readonly Dictionary<RegionPos, int> _candidates = new();
    private readonly List<(RegionPos Pos, int Dist)> _ordered = new();

    public RegionActivity(RegionActivityOptions options)
    {
        if (options.WakeRadius < 0) throw new ArgumentOutOfRangeException(nameof(options), "WakeRadius must be >= 0.");
        if (options.KeepRadius < options.WakeRadius) throw new ArgumentOutOfRangeException(nameof(options), "KeepRadius must be >= WakeRadius.");
        if (options.FreezeTicks < 1) throw new ArgumentOutOfRangeException(nameof(options), "FreezeTicks must be >= 1.");
        if (options.MaxWakeupsPerTick < 1) throw new ArgumentOutOfRangeException(nameof(options), "MaxWakeupsPerTick must be >= 1.");
        if (options.RegionLimit < 0) throw new ArgumentOutOfRangeException(nameof(options), "RegionLimit must be >= 0.");
        if (options.MaxPinnedActiveRegions < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxPinnedActiveRegions must be >= 0.");
        _options = options;
    }

    public RegionActivity() : this(RegionActivityOptions.Standard) { }

    public RegionActivityOptions Options => _options;

    public int ActiveCount => _active.Count;

    /// <summary>True if the region is currently ACTIVE.</summary>
    public bool IsActive(RegionPos pos) => _active.ContainsKey(pos);

    /// <summary>
    /// Advances activity by one update. <paramref name="woken"/> and <paramref name="frozen"/> are cleared first.
    /// <paramref name="isResident"/> reports which regions are in memory; only resident regions may be active.
    /// </summary>
    public void Update(
        long tick,
        ReadOnlySpan<Double3> viewers,
        ReadOnlySpan<RegionPos> pins,
        Func<RegionPos, bool> isResident,
        List<RegionWake> woken,
        List<RegionPos> frozen)
    {
        ArgumentNullException.ThrowIfNull(isResident);
        ArgumentNullException.ThrowIfNull(woken);
        ArgumentNullException.ThrowIfNull(frozen);
        woken.Clear();
        frozen.Clear();

        // 1. Anything no longer resident stops at once.
        _scratch.Clear();
        foreach (var kv in _active)
        {
            if (!isResident(kv.Key)) _scratch.Add(kv.Key);
        }
        SortRegions(_scratch);
        for (int i = 0; i < _scratch.Count; i++)
        {
            Freeze(_scratch[i], tick, frozen);
        }

        // 2. Sources: viewer regions and pins, deduplicated and sorted.
        _sources.Clear();
        for (int i = 0; i < viewers.Length; i++)
        {
            var v = viewers[i];
            _sources.Add(new RegionPos(RegionOf(v.X), RegionOf(v.Z)));
        }
        for (int i = 0; i < pins.Length; i++)
        {
            _sources.Add(pins[i]);
        }
        SortRegions(_sources);
        int n = 0;
        for (int i = 0; i < _sources.Count; i++)
        {
            if (n == 0 || _sources[n - 1] != _sources[i]) _sources[n++] = _sources[i];
        }
        _sources.RemoveRange(n, _sources.Count - n);

        // 3. Refresh active regions near a source (keep radius).
        _scratch.Clear();
        foreach (var kv in _active) _scratch.Add(kv.Key);
        for (int i = 0; i < _scratch.Count; i++)
        {
            var pos = _scratch[i];
            if (IsNear(pos, _options.KeepRadius)) _active[pos] = tick;
        }

        // 4. Freeze active regions idle for FreezeTicks.
        _scratch.Clear();
        foreach (var kv in _active)
        {
            if (tick - kv.Value >= _options.FreezeTicks) _scratch.Add(kv.Key);
        }
        SortRegions(_scratch);
        for (int i = 0; i < _scratch.Count; i++)
        {
            Freeze(_scratch[i], tick, frozen);
        }

        // 5. Wake candidates within WakeRadius, nearest first.
        _candidates.Clear();
        int w = _options.WakeRadius;
        for (int s = 0; s < _sources.Count; s++)
        {
            var src = _sources[s];
            for (int dx = -w; dx <= w; dx++)
            {
                for (int dz = -w; dz <= w; dz++)
                {
                    var pos = new RegionPos(src.X + dx, src.Z + dz);
                    if (_active.ContainsKey(pos) || !InLimit(pos)) continue;
                    int d = dx * dx + dz * dz;
                    if (_candidates.TryGetValue(pos, out int old))
                    {
                        if (d < old) _candidates[pos] = d;
                    }
                    else
                    {
                        _candidates.Add(pos, d);
                    }
                }
            }
        }
        _ordered.Clear();
        foreach (var kv in _candidates) _ordered.Add((kv.Key, kv.Value));
        _ordered.Sort(static (a, b) =>
        {
            int c = a.Dist.CompareTo(b.Dist);
            if (c != 0) return c;
            c = a.Pos.X.CompareTo(b.Pos.X);
            return c != 0 ? c : a.Pos.Z.CompareTo(b.Pos.Z);
        });
        // Pinned regions already ACTIVE count against MaxPinnedActiveRegions; pinned wakes stop at the budget.
        int pinnedActive = 0;
        foreach (var kv in _active)
        {
            if (IsPinned(kv.Key, pins)) pinnedActive++;
        }
        int wakes = 0;
        for (int i = 0; i < _ordered.Count && wakes < _options.MaxWakeupsPerTick; i++)
        {
            var pos = _ordered[i].Pos;
            if (!isResident(pos)) continue;
            bool pinned = IsPinned(pos, pins);
            if (pinned && pinnedActive >= _options.MaxPinnedActiveRegions) continue;
            if (pinned) pinnedActive++;
            long frozenTicks = 0;
            if (_frozenAt.Remove(pos, out long at)) frozenTicks = tick - at;
            _active[pos] = tick;
            woken.Add(new RegionWake(pos, frozenTicks));
            wakes++;
        }
    }

    private void Freeze(RegionPos pos, long tick, List<RegionPos> frozen)
    {
        _active.Remove(pos);
        _frozenAt[pos] = tick;
        frozen.Add(pos);
    }

    private bool IsNear(RegionPos pos, int radius)
    {
        for (int s = 0; s < _sources.Count; s++)
        {
            var src = _sources[s];
            if (Math.Abs(pos.X - src.X) <= radius && Math.Abs(pos.Z - src.Z) <= radius) return true;
        }
        return false;
    }

    private static bool IsPinned(RegionPos pos, ReadOnlySpan<RegionPos> pins)
    {
        for (int i = 0; i < pins.Length; i++)
        {
            if (pins[i] == pos) return true;
        }
        return false;
    }

    private bool InLimit(RegionPos pos)
    {
        int lim = _options.RegionLimit;
        return pos.X >= -lim && pos.X <= lim && pos.Z >= -lim && pos.Z <= lim;
    }

    internal static int RegionOf(double coord)
    {
        int cell = (int)Math.Floor(coord);
        int side = WorldLayout.RegionCells;
        return cell >= 0 ? cell / side : -((-cell + side - 1) / side);
    }

    private static void SortRegions(List<RegionPos> list)
    {
        list.Sort(static (a, b) =>
        {
            int c = a.X.CompareTo(b.X);
            return c != 0 ? c : a.Z.CompareTo(b.Z);
        });
    }
}
