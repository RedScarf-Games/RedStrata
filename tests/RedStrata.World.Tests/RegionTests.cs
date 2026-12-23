using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Regions;
using Viewer = RedStrata.World.Regions.RegionResidency.Viewer;

namespace RedStrata.World.Tests;

public sealed class RegionActivityTests
{
    private static readonly RegionActivityOptions Defaults = RegionActivityOptions.Standard;

    [Test]
    public void RegionWakesNearestFirstFourPerTick()
    {
        var activity = new RegionActivity(Defaults);
        var viewers = new[] { new Double3(0, 0, 0) };
        var woken = new List<RegionWake>();
        var frozen = new List<RegionPos>();

        activity.Update(1, viewers, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.Equal(4, woken.Count);
        Assert.Equal(new RegionPos(0, 0), woken[0].Pos);
        Assert.Equal(new RegionPos(-1, 0), woken[1].Pos);
        Assert.Equal(new RegionPos(0, -1), woken[2].Pos);
        Assert.Equal(new RegionPos(0, 1), woken[3].Pos);

        activity.Update(2, viewers, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.Equal(4, woken.Count);
        activity.Update(3, viewers, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.Equal(1, woken.Count);
        Assert.Equal(9, activity.ActiveCount);
    }

    [Test]
    public void NonResidentRegionsNeverWake()
    {
        var activity = new RegionActivity(Defaults);
        var woken = new List<RegionWake>();
        var frozen = new List<RegionPos>();
        activity.Update(1, new[] { new Double3(0, 0, 0) }, ReadOnlySpan<RegionPos>.Empty, _ => false, woken, frozen);
        Assert.Equal(0, woken.Count);
        Assert.False(activity.IsActive(new RegionPos(0, 0)));
    }

    [Test]
    public void FreezeOnlyAfterFreezeDelayBeyondKeepRadius()
    {
        var activity = new RegionActivity(Defaults);
        var woken = new List<RegionWake>();
        var frozen = new List<RegionPos>();
        var near = new[] { new Double3(0, 0, 0) };
        var far = new[] { new Double3(128 * 10, 0, 128 * 10) };

        activity.Update(1, near, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        activity.Update(2, far, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.Equal(0, frozen.Count);

        activity.Update(1000, far, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.Equal(0, frozen.Count);
        Assert.True(activity.IsActive(new RegionPos(0, 0)));

        activity.Update(1300, far, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.True(frozen.Contains(new RegionPos(0, 0)));
        Assert.False(activity.IsActive(new RegionPos(0, 0)));
    }

    [Test]
    public void ReturnBeforeTimeoutKeepsRegionActive()
    {
        var activity = new RegionActivity(Defaults);
        var woken = new List<RegionWake>();
        var frozen = new List<RegionPos>();
        var near = new[] { new Double3(0, 0, 0) };
        var far = new[] { new Double3(128 * 10, 0, 128 * 10) };

        activity.Update(1, near, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        activity.Update(2, far, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        activity.Update(600, near, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        activity.Update(2000, near, ReadOnlySpan<RegionPos>.Empty, _ => true, woken, frozen);
        Assert.True(activity.IsActive(new RegionPos(0, 0)));
        Assert.False(frozen.Contains(new RegionPos(0, 0)));
    }

    [Test]
    public void PinsActLikeViewers()
    {
        var activity = new RegionActivity(Defaults);
        var woken = new List<RegionWake>();
        var frozen = new List<RegionPos>();
        var pins = new[] { new RegionPos(5, 5) };
        activity.Update(1, ReadOnlySpan<Double3>.Empty, pins, _ => true, woken, frozen);
        Assert.True(activity.IsActive(new RegionPos(5, 5)));
    }

    [Test]
    public void InputOrderDoesNotChangeResult()
    {
        var a = new RegionActivity(Defaults);
        var b = new RegionActivity(Defaults);
        var wokenA = new List<RegionWake>();
        var wokenB = new List<RegionWake>();
        var frozen = new List<RegionPos>();
        var v1 = new Double3(0, 0, 0);
        var v2 = new Double3(128 * 3, 0, 0);
        a.Update(1, new[] { v1, v2 }, ReadOnlySpan<RegionPos>.Empty, _ => true, wokenA, frozen);
        b.Update(1, new[] { v2, v1 }, ReadOnlySpan<RegionPos>.Empty, _ => true, wokenB, frozen);
        Assert.Equal(wokenA.Count, wokenB.Count);
        for (int i = 0; i < wokenA.Count; i++)
        {
            Assert.Equal(wokenA[i].Pos, wokenB[i].Pos);
        }
    }

    [Test]
    public void InvalidOptionsThrow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegionActivity(new RegionActivityOptions(WakeRadius: 3, KeepRadius: 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegionActivity(new RegionActivityOptions(MaxWakeupsPerTick: 0)));
    }
}

public sealed class RegionResidencyTests
{
    private const long S = 1_000_000_000L;
    private const long Step = S / 20;

    private static RegionResidencyConfig Config(int maxResident, int maxAttach, int maxDetach) =>
        new(maxResident, 60 * S, 120 * S, 120, 32, 2, 5, maxAttach, 1, 1 << 20, maxDetach);

    private static readonly Viewer Home = Viewer.At(64, 64);

    private static bool HasLoad(RegionResidency.Plan plan, RegionPos pos)
    {
        foreach (RegionResidency.LoadRequest load in plan.Loads)
        {
            if (load.Pos == pos)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDetach(RegionResidency.Plan plan, RegionPos pos, bool dirty)
    {
        foreach (RegionResidency.DetachRequest d in plan.Detaches)
        {
            if (d.Pos == pos && d.Dirty == dirty)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasRelease(RegionResidency.Plan plan, RegionPos pos)
    {
        foreach (RegionPos p in plan.Releases)
        {
            if (p == pos)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Ticks until loads arrive and attaches are done, delivering each load as 100 bytes.</summary>
    private static void Settle(RegionResidency residency, ref long now, ReadOnlySpan<Viewer> viewers, long committed)
    {
        for (int i = 0; i < 40; i++)
        {
            now += Step;
            RegionResidency.Plan plan = residency.Tick(now, viewers, committed);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
            {
                residency.Arrived(load.Pos, load.Ticket, 100);
            }
        }
    }

    [Test]
    public void InterestSquareLoadsNineRegionsWithCenterFirst()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        long now = 0;
        var viewers = new[] { Home };
        RegionResidency.Plan plan = residency.Tick(now += Step, viewers, 0);
        Assert.True(HasLoad(plan, new RegionPos(0, 0)));
        Assert.True(HasLoad(plan, new RegionPos(-1, 1)));
        Assert.False(HasLoad(plan, new RegionPos(2, 0)));
        Assert.Equal(0.0, plan.Loads[0].Priority);
        foreach (RegionResidency.LoadRequest load in plan.Loads)
        {
            residency.Arrived(load.Pos, load.Ticket, 100);
        }

        Settle(residency, ref now, viewers, 0);
        Assert.Equal(9, residency.Count(RegionResidency.RegionState.Resident));
    }

    [Test]
    public void ViewerAtMinusOneWantsItsOwnAndCenterRegion()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        RegionResidency.Plan plan = residency.Tick(Step, new[] { Viewer.At(-1, -1) }, 0);
        Assert.True(HasLoad(plan, new RegionPos(-1, -1)));
        Assert.True(HasLoad(plan, new RegionPos(0, 0)));
    }

    [Test]
    public void AttachBudgetSpreadsAcrossTicks()
    {
        var residency = new RegionResidency(Config(64, 4, 8));
        var viewers = new[] { Home };
        long now = 0;
        // Deliver every load as it is issued so attaches are gated only by the budget.
        for (int i = 0; i < 3; i++)
        {
            RegionResidency.Plan plan = residency.Tick(now += S / 20, viewers, 0);
            Assert.True(plan.Attaches.Count <= 4);
            foreach (RegionResidency.LoadRequest load in plan.Loads)
            {
                residency.Arrived(load.Pos, load.Ticket, 100);
            }
        }

        Settle(residency, ref now, viewers, 0);
        Assert.Equal(9, residency.Count(RegionResidency.RegionState.Resident));
    }

    [Test]
    public void VelocityPrefetchReachesAheadOfViewer()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        var moving = new[] { new RegionResidency.Viewer(64, 64, 40, 0) };
        RegionResidency.Plan plan = residency.Tick(Step, moving, 0);
        Assert.True(HasLoad(plan, new RegionPos(3, 0)));

        var still = new RegionResidency(Config(64, 64, 8));
        RegionResidency.Plan stillPlan = still.Tick(Step, new[] { Home }, 0);
        Assert.False(HasLoad(stillPlan, new RegionPos(3, 0)));
    }

    [Test]
    public void IdleCleanRegionsDropAfterIdleTicks()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        long now = 0;
        var viewers = new[] { Home };
        Settle(residency, ref now, viewers, 0);
        long idleStart = now;
        var none = ReadOnlySpan<RegionResidency.Viewer>.Empty;

        RegionResidency.Plan plan = residency.Tick(idleStart + 59 * S, none, 0);
        Assert.Equal(0, plan.Detaches.Count);

        plan = residency.Tick(idleStart + 61 * S, none, 0);
        Assert.Equal(8, plan.Detaches.Count);

        plan = residency.Tick(idleStart + 62 * S, none, 0);
        Assert.Equal(1, plan.Detaches.Count);
        Assert.Equal(0, residency.Held);
    }

    [Test]
    public void DirtyRegionIsWrittenBackBeforeRelease()
    {
        var residency = new RegionResidency(Config(64, 64, 16));
        long now = 0;
        var viewers = new[] { Home };
        var home = new RegionPos(0, 0);
        Settle(residency, ref now, viewers, 0);
        Assert.True(residency.MarkDirty(home));

        long idleStart = now;
        var none = ReadOnlySpan<RegionResidency.Viewer>.Empty;
        RegionResidency.Plan plan = residency.Tick(idleStart + 61 * S, none, 0);
        Assert.True(HasDetach(plan, home, true));
        Assert.True(residency.Submitted(home, 7));
        Assert.Equal(RegionResidency.RegionState.Writeback, residency.State(home));

        plan = residency.Tick(idleStart + 62 * S, none, 6);
        Assert.False(HasRelease(plan, home));

        plan = residency.Tick(idleStart + 63 * S, none, 7);
        Assert.True(HasRelease(plan, home));
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(home));
    }

    [Test]
    public void WritebackWithoutSubmittedRevisionIsNeverReleased()
    {
        var residency = new RegionResidency(Config(64, 64, 16));
        long now = 0;
        var home = new RegionPos(0, 0);
        Settle(residency, ref now, new[] { Home }, 0);
        residency.MarkDirty(home);
        var none = ReadOnlySpan<RegionResidency.Viewer>.Empty;
        residency.Tick(now + 61 * S, none, 0);
        RegionResidency.Plan plan = residency.Tick(now + 62 * S, none, long.MaxValue);
        Assert.False(HasRelease(plan, home));
        Assert.Equal(RegionResidency.RegionState.Writeback, residency.State(home));
    }

    [Test]
    public void InterestDuringWritebackRevivesWithoutReload()
    {
        var residency = new RegionResidency(Config(64, 64, 16));
        long now = 0;
        var home = new RegionPos(0, 0);
        Settle(residency, ref now, new[] { Home }, 0);
        residency.MarkDirty(home);
        var none = ReadOnlySpan<RegionResidency.Viewer>.Empty;
        residency.Tick(now + 61 * S, none, 0);
        residency.Submitted(home, 7);

        RegionResidency.Plan plan = residency.Tick(now + 62 * S, new[] { Home }, 0);
        Assert.True(plan.Revives.Contains(home));
        Assert.False(HasLoad(plan, home));
        Assert.Equal(RegionResidency.RegionState.Dirty, residency.State(home));

        plan = residency.Tick(now + 63 * S, new[] { Home }, 9);
        Assert.False(HasRelease(plan, home));
    }

    [Test]
    public void LruEvictsOldestUnpinnedRegionOverMaxResident()
    {
        var residency = new RegionResidency(new RegionResidencyConfig(4, 60 * S, 120 * S, 10, 0, 2, 5, 20, 1, 1 << 20, 8));
        long now = 0;
        var a = new RegionPos(0, 0);
        var viewerA = new[] { Viewer.At(0, 0) };
        Settle(residency, ref now, viewerA, 0);
        Assert.Equal(4, residency.Count(RegionResidency.RegionState.Resident));

        var e = Viewer.At(128 * 5, 0);
        Settle(residency, ref now, new[] { e }, 0);
        Assert.True(residency.Resident(new RegionPos(5, 0)));
        Assert.Equal(4, residency.Count(RegionResidency.RegionState.Resident));
    }

    [Test]
    public void EvictionNeverTakesPinnedRegions()
    {
        var residency = new RegionResidency(new RegionResidencyConfig(1, 60 * S, 120 * S, 10, 0, 2, 5, 4, 1, 1 << 20, 8));
        long now = 0;
        var home = new RegionPos(0, 0);
        residency.Pin(home, now);
        for (int i = 0; i < 40; i++)
        {
            residency.Pin(home, now);
            RegionResidency.Plan settlePlan = residency.Tick(now += Step, ReadOnlySpan<RegionResidency.Viewer>.Empty, 0);
            foreach (RegionResidency.LoadRequest load in settlePlan.Loads)
            {
                residency.Arrived(load.Pos, load.Ticket, 100);
            }
        }
        Assert.True(residency.Resident(home));
        residency.Pin(home, now);
        RegionResidency.Plan plan = residency.Tick(now += Step, new[] { Viewer.At(128 * 5, 0) }, 0);
        Assert.False(HasDetach(plan, home, false));
    }

    [Test]
    public void SaturationIsReportedOnlyOnFirstTick()
    {
        var residency = new RegionResidency(new RegionResidencyConfig(2, 60 * S, 120 * S, 10, 0, 2, 5, 20, 1, 1 << 20, 8));
        long now = 0;
        var viewers = new[] { Viewer.At(0, 0) };
        RegionResidency.Plan first = residency.Tick(now += Step, viewers, 0);
        Assert.True(first.SaturatedNow || first.Saturated);
        RegionResidency.Plan second = residency.Tick(now += Step, viewers, 0);
        Assert.False(second.SaturatedNow);
    }

    [Test]
    public void FailureIsStickyUntilCleared()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        var home = new RegionPos(0, 0);
        RegionResidency.Plan plan = residency.Tick(S / 20, new[] { Home }, 0);
        long ticket = residency.Ticket(home);
        Assert.True(residency.Failed(home, ticket));
        Assert.Equal(RegionResidency.RegionState.Failed, residency.State(home));
        Assert.False(residency.Arrived(home, ticket, 100));
        plan = residency.Tick(2 * S / 20, new[] { Home }, 0);
        Assert.False(HasLoad(plan, home));
        Assert.True(residency.ClearFailed(home));
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(home));
    }

    [Test]
    public void StaleTicketIsRejected()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        var home = new RegionPos(0, 0);
        residency.Tick(S / 20, new[] { Home }, 0);
        long oldTicket = residency.Ticket(home);
        residency.Tick(2 * S / 20, ReadOnlySpan<RegionResidency.Viewer>.Empty, 0);
        residency.Tick(3 * S / 20, new[] { Home }, 0);
        long current = residency.Ticket(home);
        Assert.NotEqual(oldTicket, current);
        Assert.False(residency.Arrived(home, oldTicket, 100));
        Assert.True(residency.Arrived(home, current, 100));
    }

    [Test]
    public void InstancesShareNothing()
    {
        var a = new RegionResidency(Config(64, 64, 8));
        var b = new RegionResidency(Config(64, 64, 8));
        a.Tick(S / 20, new[] { Home }, 0);
        Assert.Equal(0, b.Held);
    }

    [Test]
    public void InvalidConfigThrowsAndStandardIsSane()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegionResidencyConfig(0, 60 * S, 120 * S, 120, 32, 2, 5, 4, 1, 1 << 20, 8));
        Assert.Equal(4096, RegionResidencyConfig.Standard().MaxResident);
    }

    [Test]
    public void LoadIsListedOnceUnlessRefused()
    {
        var residency = new RegionResidency(Config(64, 64, 8));
        var home = new RegionPos(0, 0);
        RegionResidency.Plan first = residency.Tick(S / 20, new[] { Home }, 0);
        Assert.True(HasLoad(first, home));
        RegionResidency.Plan second = residency.Tick(2 * S / 20, new[] { Home }, 0);
        Assert.False(HasLoad(second, home));

        long ticket = residency.Ticket(home);
        Assert.True(residency.Refused(home, ticket));
        RegionResidency.Plan third = residency.Tick(3 * S / 20, new[] { Home }, 0);
        Assert.True(HasLoad(third, home));
    }

    [Test]
    public void PreemptionEvictsLowerPriorityRegionOnly()
    {
        var residency = new RegionResidency(new RegionResidencyConfig(2, 60 * S, 120 * S, 10, 0, 2, 5, 20, 1, 1 << 20, 8));
        long now = 0;
        var viewers = new[] { Viewer.At(128 * 5, 0), Viewer.At(128 * 6, 0) };
        Settle(residency, ref now, viewers, 0);
        Assert.Equal(2, residency.Held);
        RegionResidency.Plan plan = residency.Tick(now += Step, new[] { Viewer.At(128 * 10, 0) }, 0);
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(new RegionPos(10, 0)));
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(new RegionPos(5, 0)));
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(new RegionPos(6, 0)));
        Assert.Equal(2, plan.Detaches.Count);
        Assert.False(HasDetach(plan, new RegionPos(5, 0), true));
        Assert.False(HasDetach(plan, new RegionPos(6, 0), true));
    }

    [Test]
    public void DirtyRegionIsNeverPreempted()
    {
        var residency = new RegionResidency(new RegionResidencyConfig(1, 60 * S, 120 * S, 10, 0, 2, 5, 20, 1, 1 << 20, 8));
        long now = 0;
        var b = new RegionPos(5, 0);
        Settle(residency, ref now, new[] { Viewer.At(128 * 5 + 64, 64) }, 0);
        Assert.True(residency.MarkDirty(b));
        RegionResidency.Plan plan = residency.Tick(now += Step, new[] { Viewer.At(128 * 10 + 64, 64) }, 0);
        // Dirty evictions go through writeback (saved, never silently dropped); they are not preempted.
        Assert.True(HasDetach(plan, b, true));
        Assert.False(HasDetach(plan, b, false));
        Assert.Equal(RegionResidency.RegionState.Writeback, residency.State(b));
        Assert.Equal(RegionResidency.RegionState.Absent, residency.State(new RegionPos(10, 0)));
    }
}

public sealed class ClaimIndexTests
{
    [Test]
    public void ClaimAddRejectsOverlapAndAllowsAdjacency()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 100, 0, 0, 16, 16));
        Assert.False(index.Add(2, 101, 10, 10, 20, 20));
        Assert.True(index.Add(2, 102, 17, 0, 20, 16));
        Assert.Equal(2, index.Count);
    }

    [Test]
    public void ClaimResizeGrowsFrom17To33To49()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 7, 0, 0, 16, 16));
        Assert.True(index.Resize(7, 0, 0, 32, 32));
        Assert.True(index.Resize(7, 0, 0, 48, 48));
        Assert.True(index.TryGet(7, out ClaimIndex.Claim claim));
        Assert.Equal(49, claim.Width);
        Assert.Equal(49, claim.Depth);
        Assert.False(index.Resize(99, 0, 0, 1, 1));
    }

    [Test]
    public void ResizeRejectsOverlapAndLeavesClaimUnchanged()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 1, 0, 0, 16, 16));
        Assert.True(index.Add(2, 2, 20, 0, 36, 16));
        Assert.False(index.Resize(1, 0, 0, 24, 16));
        Assert.True(index.TryGet(1, out ClaimIndex.Claim claim));
        Assert.Equal(16, claim.MaxX);
    }

    [Test]
    public void ClaimAtFindsAcrossChunkBordersAndNegativeCoordinates()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 1, -20, -20, -5, -5));
        Assert.True(index.Add(2, 2, 14, 14, 18, 18));

        Assert.True(index.TryClaimAt(-16, -16, out ClaimIndex.Claim hit));
        Assert.Equal(1UL, hit.Id);
        Assert.True(index.TryClaimAt(15, 15, out hit));
        Assert.Equal(2UL, hit.Id);
        Assert.True(index.TryClaimAt(16, 16, out hit));
        Assert.Equal(2UL, hit.Id);
        Assert.False(index.TryClaimAt(0, 0, out _));
    }

    [Test]
    public void RemoveFreesTheArea()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 1, 0, 0, 16, 16));
        Assert.True(index.Remove(1));
        Assert.False(index.Remove(1));
        Assert.False(index.TryClaimAt(5, 5, out _));
        Assert.True(index.Add(2, 2, 0, 0, 16, 16));
    }

    [Test]
    public void EnumerationIsSortedAndDeduplicated()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 30, 0, 0, 40, 4));
        Assert.True(index.Add(1, 10, 50, 0, 60, 4));
        Assert.True(index.Add(1, 20, 100, 0, 110, 4));
        var list = new List<ClaimIndex.Claim>();

        index.ClaimsInChunk(0, 0, list);
        Assert.Equal(1, list.Count);
        Assert.Equal(30UL, list[0].Id);

        index.ClaimsInRegion(0, 0, list);
        Assert.Equal(3, list.Count);
        Assert.Equal(10UL, list[0].Id);
        Assert.Equal(20UL, list[1].Id);
        Assert.Equal(30UL, list[2].Id);
    }

    [Test]
    public void ClaimsAcrossChunkBoundaryAppearInBothChunks()
    {
        var index = new ClaimIndex();
        Assert.True(index.Add(1, 5, 10, 0, 20, 0));
        var list = new List<ClaimIndex.Claim>();
        index.ClaimsInChunk(0, 0, list);
        Assert.Equal(1, list.Count);
        index.ClaimsInChunk(1, 0, list);
        Assert.Equal(1, list.Count);
    }
}
