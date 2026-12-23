using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Regions;
using Viewer = RedStrata.World.Regions.RegionResidency.Viewer;

namespace RedStrata.World.Tests;

public sealed class RegionGapTests
{
    private const long S = 1_000_000_000L;
    private const long Step = S / 20;

    private static readonly Viewer[] NoViewers = Array.Empty<Viewer>();

    private static RegionResidency Make(int maxResident, long idleNanos = 60 * S) =>
        new(new RegionResidencyConfig(maxResident, idleNanos, 120 * S, 120, 32, 2, 5, 20, 1, 1 << 20, 8));

    private static bool Contains(List<RegionPos> list, RegionPos pos)
    {
        foreach (RegionPos p in list)
            if (p == pos) return true;
        return false;
    }

    private static bool Detached(RegionResidency.Plan plan, RegionPos pos)
    {
        foreach (RegionResidency.DetachRequest d in plan.Detaches)
            if (d.Pos == pos) return true;
        return false;
    }

    [Test]
    public void RegionGapBudgetRefusesPinnedWakesOverMaxPinnedActive()
    {
        var options = new RegionActivityOptions(0, 0, 1200, 4, int.MaxValue, 1);
        var activity = new RegionActivity(options);
        var pins = new[] { new RegionPos(9, 9), new RegionPos(0, 0), new RegionPos(5, 0) };
        var woken = new List<RegionWake>();
        var frozen = new List<RegionPos>();

        activity.Update(1, ReadOnlySpan<Double3>.Empty, pins, _ => true, woken, frozen);

        Assert.Equal(1, woken.Count);
        Assert.Equal(new RegionPos(0, 0), woken[0].Pos);
        Assert.Equal(1, activity.ActiveCount);
        Assert.False(activity.IsActive(new RegionPos(5, 0)));
        Assert.False(activity.IsActive(new RegionPos(9, 9)));
    }

    [Test]
    public void RegionGapPinRenewalIsCappedAtMaxPinNanos()
    {
        RegionResidency residency = Make(1);
        var a = new RegionPos(0, 0);
        var b = new RegionPos(7, 7);
        long now = S;
        bool loaded = false;

        // Renew A every tick for longer than the 120 s cap; it gets loaded on the way.
        while (now - S < 125 * S)
        {
            now += Step;
            residency.Pin(a, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
                if (load.Pos == a) residency.Arrived(a, load.Ticket, 100);
            loaded = residency.Resident(a) || loaded;
        }
        Assert.True(loaded);

        // Pinning B now needs A's room. A's pin is past the cap, so it must be evicted.
        bool evicted = false;
        for (int i = 0; i < 10 && !evicted; i++)
        {
            now += Step;
            residency.Pin(b, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            evicted = Detached(plan, a);
        }
        Assert.True(evicted);
    }

    [Test]
    public void RegionGapRenewalWithinCapKeepsPinnedRegion()
    {
        RegionResidency residency = Make(1);
        var a = new RegionPos(0, 0);
        var b = new RegionPos(7, 7);
        long now = S;

        for (int i = 0; i < 40; i++)
        {
            now += Step;
            residency.Pin(a, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
                if (load.Pos == a) residency.Arrived(a, load.Ticket, 100);
        }
        Assert.True(residency.Resident(a));

        // A is still inside its 120 s window, so it must not be evicted for B.
        for (int i = 0; i < 20; i++)
        {
            now += Step;
            residency.Pin(a, now);
            residency.Pin(b, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            Assert.False(Detached(plan, a));
        }
    }

    [Test]
    public void RegionGapOneTickGapStartsFreshPinWindow()
    {
        // Idle eviction is pushed far out so only pin logic can release A.
        RegionResidency residency = Make(1, 10_000 * S);
        var a = new RegionPos(0, 0);
        var b = new RegionPos(7, 7);
        long now = S;

        for (int i = 0; i < 40; i++)
        {
            now += Step;
            residency.Pin(a, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
                if (load.Pos == a) residency.Arrived(a, load.Ticket, 100);
        }
        Assert.True(residency.Resident(a));

        // Renew until 100 s, skip one tick (the gap), then renew again from 101 s.
        while (now - S < 100 * S)
        {
            now += Step;
            residency.Pin(a, now);
            residency.Tick(now, NoViewers, 0);
        }
        now += Step;
        residency.Tick(now, NoViewers, 0);
        now += Step;
        residency.Pin(a, now);
        residency.Tick(now, NoViewers, 0);
        long restart = now;

        // 130 s after the first pin, but only ~30 s after the restart: A stays wanted.
        while (now - restart < 30 * S)
        {
            now += Step;
            residency.Pin(a, now);
            residency.Tick(now, NoViewers, 0);
        }
        for (int i = 0; i < 10; i++)
        {
            now += Step;
            residency.Pin(a, now);
            residency.Pin(b, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            Assert.False(Detached(plan, a));
        }
    }

    [Test]
    public void RegionGapPendingWritebackCountsAsRoomForLoads()
    {
        RegionResidency residency = Make(1);
        var a = new RegionPos(0, 0);
        var b = new RegionPos(7, 7);
        var c = new RegionPos(9, 9);
        long now = S;

        for (int i = 0; i < 40; i++)
        {
            now += Step;
            residency.Pin(a, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
                if (load.Pos == a) residency.Arrived(a, load.Ticket, 100);
        }
        Assert.True(residency.MarkDirty(a));

        // Evict dirty A for B: A goes to Writeback and is not yet submitted.
        bool evicted = false;
        for (int i = 0; i < 10 && !evicted; i++)
        {
            now += Step;
            residency.Pin(b, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            evicted = Detached(plan, a);
        }
        Assert.True(evicted);
        Assert.Equal(RegionResidency.RegionState.Writeback, residency.State(a));

        // The pending writeback is room: with it counted, C's arrival must not evict B.
        now += Step;
        residency.Pin(c, now);
        residency.Pin(b, now);
        RegionResidency.Plan next = residency.Tick(now, NoViewers, 0);
        Assert.False(Detached(next, b));
        Assert.Equal(RegionResidency.RegionState.Writeback, residency.State(a));
    }

    [Test]
    public void RegionGapRefusedWritebackIsRetriedAndNotLost()
    {
        RegionResidency residency = Make(1);
        var a = new RegionPos(0, 0);
        var b = new RegionPos(7, 7);
        long now = S;

        for (int i = 0; i < 40; i++)
        {
            now += Step;
            residency.Pin(a, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
                if (load.Pos == a) residency.Arrived(a, load.Ticket, 100);
        }
        Assert.True(residency.MarkDirty(a));

        bool evicted = false;
        for (int i = 0; i < 10 && !evicted; i++)
        {
            now += Step;
            residency.Pin(b, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            evicted = Detached(plan, a);
        }
        Assert.True(evicted);

        // The writeback was not submitted (refused by the store): it must be retried and kept.
        for (int i = 0; i < 3; i++)
        {
            now += Step;
            residency.Pin(b, now);
            RegionResidency.Plan plan = residency.Tick(now, NoViewers, 0);
            Assert.True(Contains(plan.Retries, a));
            Assert.False(Contains(plan.Releases, a));
            Assert.Equal(RegionResidency.RegionState.Writeback, residency.State(a));
        }

        // Once accepted and committed, it is released.
        Assert.True(residency.Submitted(a, 1));
        now += Step;
        RegionResidency.Plan done = residency.Tick(now, NoViewers, 1);
        Assert.True(Contains(done.Releases, a));
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(a));
    }
}
