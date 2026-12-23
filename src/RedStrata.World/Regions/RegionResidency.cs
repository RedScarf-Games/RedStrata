using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Regions;

/// <summary>
/// Decides which regions are loaded, attached, detached and written back. The caller performs I/O and
/// reports results through <see cref="Arrived"/>, <see cref="Failed"/>, <see cref="Refused"/>,
/// <see cref="MarkDirty"/> and <see cref="Submitted"/>. Each <see cref="Tick"/> returns a reused <see cref="Plan"/>
/// that is invalidated by the next call. Output lists are sorted explicitly, so results do not depend on
/// dictionary order.
/// </summary>
public sealed class RegionResidency
{
    /// <summary>Lifecycle state of a tracked region. Untracked regions are ABSENT.</summary>
    public enum RegionState { Absent, Loading, Resident, Dirty, Writeback, Failed }

    /// <summary>A viewer in world cell coordinates with velocity in cells per second.</summary>
    public readonly record struct Viewer(double X, double Z, double Vx, double Vz)
    {
        public static Viewer At(double x, double z) => new(x, z, 0, 0);
    }

    /// <summary>A region the caller should load under the given ticket.</summary>
    public readonly record struct LoadRequest(RegionPos Pos, double Priority, long Ticket);

    /// <summary>A region leaving memory. Dirty regions enter WRITEBACK and must be saved first.</summary>
    public readonly record struct DetachRequest(RegionPos Pos, bool Dirty);

    /// <summary>Work for the caller produced by one <see cref="Tick"/>.</summary>
    public sealed class Plan
    {
        public List<LoadRequest> Loads { get; } = new();
        public List<RegionPos> Cancels { get; } = new();
        public List<RegionPos> Attaches { get; } = new();
        public List<RegionPos> Revives { get; } = new();
        public List<DetachRequest> Detaches { get; } = new();
        public List<RegionPos> Releases { get; } = new();
        public List<RegionPos> Retries { get; } = new();

        /// <summary>True when some wanted regions could not be admitted because MaxResident is reached.</summary>
        public bool Saturated { get; internal set; }
        /// <summary>True only on the first tick of a saturated run.</summary>
        public bool SaturatedNow { get; internal set; }

        public void Clear()
        {
            Loads.Clear();
            Cancels.Clear();
            Attaches.Clear();
            Revives.Clear();
            Detaches.Clear();
            Releases.Clear();
            Retries.Clear();
            Saturated = false;
            SaturatedNow = false;
        }
    }

    private sealed class Entry
    {
        public RegionPos Pos;
        public RegionState State;
        public bool Ready;
        public long ReadyBytes;
        public bool HasBytes;
        public double Priority;
        public long LastInterest;
        public long NeedTick;
        public long Revision = -1;
        public long Order;
        public long Ticket;
        public long DetachTick;
        public bool Requested;
        public double SentPriority;
    }

    private sealed class PinState
    {
        public long Since;
        public long LastTick;
    }

    private readonly record struct Want(RegionPos Pos, double Priority);

    private readonly RegionResidencyConfig _config;
    private readonly Dictionary<RegionPos, Entry> _entries = new();
    private readonly Dictionary<RegionPos, PinState> _pins = new();
    private readonly Dictionary<RegionPos, double> _wanted = new();
    private readonly Plan _plan = new();
    private readonly List<RegionPos> _scratchPos = new();
    private readonly List<Want> _scratchFresh = new();
    private readonly List<Entry> _scratchEntries = new();
    private long _tick;
    private long _tickets;
    private long _sequence;
    private bool _wasSaturated;

    public RegionResidency(RegionResidencyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    public RegionResidencyConfig Config => _config;

    /// <summary>Regions currently held in memory (every state except FAILED).</summary>
    public int Held => CountHeld();

    /// <summary>Number of tracked regions in the given state.</summary>
    public int Count(RegionState state)
    {
        int n = 0;
        foreach (Entry e in _entries.Values)
            if (e.State == state) n++;
        return n;
    }

    public RegionState State(RegionPos pos) =>
        _entries.TryGetValue(pos, out Entry? e) ? e.State : RegionState.Absent;

    /// <summary>True for RESIDENT or DIRTY regions.</summary>
    public bool Resident(RegionPos pos)
    {
        RegionState s = State(pos);
        return s == RegionState.Resident || s == RegionState.Dirty;
    }

    /// <summary>Current load ticket for the region, or 0 when untracked.</summary>
    public long Ticket(RegionPos pos) =>
        _entries.TryGetValue(pos, out Entry? e) ? e.Ticket : 0;

    /// <summary>Parsed byte count of the region's last completed load, or 0 when none is ready.</summary>
    public long ReadyBytes(RegionPos pos) =>
        _entries.TryGetValue(pos, out Entry? e) && e.HasBytes ? e.ReadyBytes : 0;

    /// <summary>Sum of parsed bytes over every tracked region whose load completed, including regions already attached as resident.</summary>
    public long TotalReadyBytes()
    {
        long total = 0;
        foreach (Entry e in _entries.Values)
            if (e.HasBytes) total += e.ReadyBytes;
        return total;
    }

    /// <summary>Renews a pin at time <paramref name="now"/> (nanoseconds). A gap of one tick restarts its window.</summary>
    public void Pin(RegionPos pos, long now)
    {
        if (_pins.TryGetValue(pos, out PinState? p))
        {
            if (p.LastTick < _tick) p.Since = now;
            p.LastTick = _tick + 1;
        }
        else
        {
            _pins[pos] = new PinState { Since = now, LastTick = _tick + 1 };
        }
    }

    /// <summary>Reports a finished load. Returns false for stale or unknown tickets, which are ignored.</summary>
    public bool Arrived(RegionPos pos, long ticket, long parsedBytes)
    {
        if (!_entries.TryGetValue(pos, out Entry? e) || e.State != RegionState.Loading || e.Ready || e.Ticket != ticket)
            return false;
        e.Ready = true;
        e.ReadyBytes = parsedBytes;
        e.HasBytes = true;
        return true;
    }

    /// <summary>Reports a failed load. The region becomes FAILED and is never regenerated from the seed.</summary>
    public bool Failed(RegionPos pos, long ticket)
    {
        if (!_entries.TryGetValue(pos, out Entry? e) || e.State != RegionState.Loading || e.Ticket != ticket)
            return false;
        e.State = RegionState.Failed;
        e.Ready = false;
        e.HasBytes = false;
        return true;
    }

    /// <summary>Reports that the caller could not accept a load request. It is listed again with the same ticket.</summary>
    public bool Refused(RegionPos pos, long ticket)
    {
        if (!_entries.TryGetValue(pos, out Entry? e) || e.State != RegionState.Loading || e.Ticket != ticket)
            return false;
        e.Requested = false;
        return true;
    }

    /// <summary>Clears a FAILED region so it is treated as ABSENT again.</summary>
    public bool ClearFailed(RegionPos pos)
    {
        if (!_entries.TryGetValue(pos, out Entry? e) || e.State != RegionState.Failed) return false;
        _entries.Remove(pos);
        return true;
    }

    /// <summary>Marks a RESIDENT region as changed. Returns false for other states.</summary>
    public bool MarkDirty(RegionPos pos)
    {
        if (!_entries.TryGetValue(pos, out Entry? e) || e.State != RegionState.Resident) return false;
        e.State = RegionState.Dirty;
        return true;
    }

    /// <summary>Reports the revision of a writeback that was queued. The region is released once committed reaches it.</summary>
    public bool Submitted(RegionPos pos, long revision)
    {
        if (!_entries.TryGetValue(pos, out Entry? e) || e.State != RegionState.Writeback || e.Revision >= 0) return false;
        e.Revision = revision;
        return true;
    }

    /// <summary>Advances one tick and returns the work the caller must perform. The plan is reused.</summary>
    /// <param name="now">Monotonic time in nanoseconds.</param>
    /// <param name="viewers">Viewer positions and velocities.</param>
    /// <param name="committedRevision">Highest revision the store has committed.</param>
    public Plan Tick(long now, ReadOnlySpan<Viewer> viewers, long committedRevision)
    {
        _tick++;
        _plan.Clear();

        // 1. Release writebacks that are committed.
        _scratchPos.Clear();
        foreach (KeyValuePair<RegionPos, Entry> kv in _entries)
        {
            Entry e = kv.Value;
            if (e.State == RegionState.Writeback && e.Revision >= 0 && committedRevision >= e.Revision)
                _scratchPos.Add(e.Pos);
        }
        _scratchPos.Sort(ComparePos);
        foreach (RegionPos p in _scratchPos)
        {
            _entries.Remove(p);
            _plan.Releases.Add(p);
        }

        // 2. Wanted regions with their minimum priority.
        _wanted.Clear();
        for (int i = 0; i < viewers.Length; i++)
        {
            Viewer v = viewers[i];
            AddInterest(v.X, v.Z, 1);
            if (v.Vx != 0 || v.Vz != 0)
            {
                AddInterest(v.X + v.Vx * _config.PrefetchNear, v.Z + v.Vz * _config.PrefetchNear, 4);
                AddInterest(v.X + v.Vx * _config.PrefetchFar, v.Z + v.Vz * _config.PrefetchFar, 16);
            }
        }
        _scratchPos.Clear();
        foreach (KeyValuePair<RegionPos, PinState> kv in _pins)
        {
            PinState p = kv.Value;
            if (p.LastTick < _tick)
                _scratchPos.Add(kv.Key);
            else if (now - p.Since <= _config.MaxPinNanos)
                AddWanted(kv.Key, -1);
        }
        foreach (RegionPos p in _scratchPos) _pins.Remove(p);

        // 3. Refresh tracked regions; collect fresh ones.
        _scratchFresh.Clear();
        foreach (KeyValuePair<RegionPos, double> kv in _wanted)
        {
            if (!_entries.TryGetValue(kv.Key, out Entry? e))
            {
                _scratchFresh.Add(new Want(kv.Key, kv.Value));
                continue;
            }
            if (e.State == RegionState.Failed) continue;
            e.NeedTick = _tick;
            e.LastInterest = now;
            e.Priority = kv.Value;
            if (e.State == RegionState.Writeback)
            {
                e.State = RegionState.Dirty;
                e.Revision = -1;
                _plan.Revives.Add(e.Pos);
            }
        }

        // 4. Cancel loads nobody wants any more.
        _scratchPos.Clear();
        foreach (KeyValuePair<RegionPos, Entry> kv in _entries)
        {
            Entry e = kv.Value;
            if (e.State == RegionState.Loading && e.NeedTick != _tick) _scratchPos.Add(e.Pos);
        }
        _scratchPos.Sort(ComparePos);
        foreach (RegionPos p in _scratchPos)
        {
            _entries.Remove(p);
            _plan.Cancels.Add(p);
        }

        // 5. Make room: evict unwanted regions, then preempt lower-priority wanted ones.
        int max = _config.MaxResident;
        int held = CountHeld();
        _scratchFresh.Sort(CompareWant);
        int room = Math.Max(0, max - held);
        int pendingRelease = Count(RegionState.Writeback);
        int needed = Math.Max(0, _scratchFresh.Count - room - pendingRelease);

        _scratchEntries.Clear();
        foreach (KeyValuePair<RegionPos, Entry> kv in _entries)
        {
            Entry e = kv.Value;
            if ((e.State == RegionState.Resident || e.State == RegionState.Dirty) && e.NeedTick != _tick)
                _scratchEntries.Add(e);
        }
        _scratchEntries.Sort(CompareLru);
        int leaving = 0;
        for (int i = 0; i < _scratchEntries.Count && leaving < _config.MaxDetach; i++)
        {
            Entry c = _scratchEntries[i];
            bool isIdle = now - c.LastInterest >= _config.IdleNanos;
            if (!isIdle && leaving >= needed) break;
            bool dirty = c.State == RegionState.Dirty;
            if (dirty)
            {
                c.State = RegionState.Writeback;
                c.Revision = -1;
                c.DetachTick = _tick;
            }
            else
            {
                _entries.Remove(c.Pos);
                held--;
            }
            _plan.Detaches.Add(new DetachRequest(c.Pos, dirty));
            leaving++;
        }

        if (held >= max && _scratchFresh.Count > 0)
        {
            _scratchEntries.Clear();
            foreach (KeyValuePair<RegionPos, Entry> kv in _entries)
            {
                Entry e = kv.Value;
                if ((e.State == RegionState.Loading || e.State == RegionState.Resident) && e.NeedTick == _tick)
                    _scratchEntries.Add(e);
            }
            _scratchEntries.Sort(CompareVictim);
            int fi = 0;
            for (int i = 0; i < _scratchEntries.Count && held >= max && fi < _scratchFresh.Count && leaving < _config.MaxDetach; i++)
            {
                Entry v = _scratchEntries[i];
                if (v.Priority <= _scratchFresh[fi].Priority) break;
                _entries.Remove(v.Pos);
                held--;
                fi++;
                if (v.State == RegionState.Loading)
                {
                    _plan.Cancels.Add(v.Pos);
                }
                else
                {
                    _plan.Detaches.Add(new DetachRequest(v.Pos, false));
                    leaving++;
                }
            }
        }

        // Writebacks whose save was not submitted are retried.
        _scratchPos.Clear();
        foreach (KeyValuePair<RegionPos, Entry> kv in _entries)
        {
            Entry e = kv.Value;
            if (e.State == RegionState.Writeback && e.Revision < 0 && e.DetachTick < _tick)
            {
                _scratchPos.Add(e.Pos);
                e.DetachTick = _tick;
            }
        }
        _scratchPos.Sort(ComparePos);
        _plan.Retries.AddRange(_scratchPos);

        // 6. Admit fresh regions while there is room.
        int admitted = 0;
        for (int i = 0; i < _scratchFresh.Count; i++)
        {
            if (held >= max) break;
            Want w = _scratchFresh[i];
            _entries[w.Pos] = new Entry
            {
                Pos = w.Pos,
                State = RegionState.Loading,
                Priority = w.Priority,
                LastInterest = now,
                NeedTick = _tick,
                Order = _sequence++,
                Ticket = ++_tickets,
            };
            held++;
            admitted++;
        }
        bool saturated = admitted < _scratchFresh.Count;
        _plan.Saturated = saturated;
        _plan.SaturatedNow = saturated && !_wasSaturated;
        _wasSaturated = saturated;

        // 7. Issue load requests and attach ready regions within budget.
        _scratchEntries.Clear();
        foreach (KeyValuePair<RegionPos, Entry> kv in _entries)
        {
            Entry e = kv.Value;
            if (e.State != RegionState.Loading) continue;
            if (e.Ready)
            {
                _scratchEntries.Add(e);
            }
            else if (!e.Requested || Changed(e))
            {
                e.Requested = true;
                e.SentPriority = e.Priority;
                _plan.Loads.Add(new LoadRequest(e.Pos, e.Priority, e.Ticket));
            }
        }
        _plan.Loads.Sort(CompareLoad);
        _plan.Revives.Sort(ComparePos);
        _scratchEntries.Sort(CompareReady);

        int attach = _config.MaxAttach;
        int heavy = _config.MaxHeavyAttach;
        for (int i = 0; i < _scratchEntries.Count && attach > 0; i++)
        {
            Entry e = _scratchEntries[i];
            if (e.ReadyBytes > _config.HeavyBytes)
            {
                if (heavy == 0) continue;
                heavy--;
            }
            attach--;
            e.State = RegionState.Resident;
            e.Ready = false;
            _plan.Attaches.Add(e.Pos);
        }

        return _plan;
    }

    private int CountHeld()
    {
        int n = 0;
        foreach (Entry e in _entries.Values)
            if (e.State != RegionState.Failed) n++;
        return n;
    }

    private void AddWanted(RegionPos pos, double priority)
    {
        if (_wanted.TryGetValue(pos, out double existing))
        {
            if (priority < existing) _wanted[pos] = priority;
        }
        else
        {
            _wanted[pos] = priority;
        }
    }

    private void AddInterest(double cx, double cz, double weight)
    {
        int limit = _config.RegionLimit;
        double reach = _config.HalfExtent + _config.Margin;
        int x0 = ClampRegion(RegionFloor(cx - reach), limit);
        int x1 = ClampRegion(RegionFloor(cx + reach), limit);
        int z0 = ClampRegion(RegionFloor(cz - reach), limit);
        int z1 = ClampRegion(RegionFloor(cz + reach), limit);
        for (int rx = x0; rx <= x1; rx++)
        {
            for (int rz = z0; rz <= z1; rz++)
            {
                double dx = RectDistance(cx, rx * (double)WorldLayout.RegionCells, (rx + 1) * (double)WorldLayout.RegionCells);
                double dz = RectDistance(cz, rz * (double)WorldLayout.RegionCells, (rz + 1) * (double)WorldLayout.RegionCells);
                AddWanted(new RegionPos(rx, rz), (dx * dx + dz * dz) * weight);
            }
        }
    }

    private bool Changed(Entry e)
    {
        double a = e.SentPriority;
        double b = e.Priority;
        if ((a < 0) != (b < 0)) return true;
        double tolerance = Math.Max(256, 0.25 * Math.Abs(a));
        return Math.Abs(b - a) > tolerance;
    }

    private static double RectDistance(double c, double lo, double hi)
    {
        if (c < lo) return lo - c;
        if (c > hi) return c - hi;
        return 0;
    }

    private static int RegionFloor(double cell) =>
        (int)Math.Max(int.MinValue / 2, Math.Min(int.MaxValue / 2, Math.Floor(cell / WorldLayout.RegionCells)));

    private static int ClampRegion(int r, int limit) => Math.Clamp(r, -limit, limit);

    private static int ComparePos(RegionPos a, RegionPos b)
    {
        int c = a.X.CompareTo(b.X);
        return c != 0 ? c : a.Z.CompareTo(b.Z);
    }

    private static int CompareWant(Want a, Want b)
    {
        int c = a.Priority.CompareTo(b.Priority);
        return c != 0 ? c : ComparePos(a.Pos, b.Pos);
    }

    private static int CompareLoad(LoadRequest a, LoadRequest b)
    {
        int c = a.Priority.CompareTo(b.Priority);
        return c != 0 ? c : ComparePos(a.Pos, b.Pos);
    }

    private static int CompareReady(Entry a, Entry b)
    {
        int c = a.Priority.CompareTo(b.Priority);
        return c != 0 ? c : a.Order.CompareTo(b.Order);
    }

    private static int CompareLru(Entry a, Entry b)
    {
        int c = a.LastInterest.CompareTo(b.LastInterest);
        return c != 0 ? c : a.Order.CompareTo(b.Order);
    }

    private static int CompareVictim(Entry a, Entry b)
    {
        int c = b.Priority.CompareTo(a.Priority);
        return c != 0 ? c : ComparePos(a.Pos, b.Pos);
    }
}
