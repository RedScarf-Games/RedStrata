using System;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Simulation;
using RedStrata.Testing;
using RedStrata.World.Regions;

namespace RedStrata.Simulation.Tests;

/// <summary>Tests for <see cref="FrozenSync"/>: Frozen tag application and removal per region.</summary>
public static class SimFrozenSyncTests
{
    private static readonly RegionPos RegionA = new(0, 0);
    private static readonly RegionPos RegionB = new(5, 5);

    private static Entity Spawn(EntityWorld world, RegionPos pos)
    {
        Entity e = world.Create();
        world.Add(e, new RegionMember { Pos = pos });
        return e;
    }

    private static void Sync(EntityWorld world, ReadOnlySpan<RegionWake> woken, ReadOnlySpan<RegionPos> frozen)
    {
        CommandBuffer commands = new CommandBuffer();
        FrozenSync.Apply(world, commands, woken, frozen);
        commands.Playback(world);
    }

    [Test]
    public static void MembersOfFrozenRegionGetFrozenTag()
    {
        EntityWorld world = new EntityWorld();
        Entity a = Spawn(world, RegionA);
        Entity b = Spawn(world, RegionB);

        RegionPos[] frozen = { RegionA };
        Sync(world, ReadOnlySpan<RegionWake>.Empty, frozen);

        Assert.True(world.Has<Frozen>(a), "member of frozen region is tagged");
        Assert.False(world.Has<Frozen>(b), "member of other region is not tagged");
    }

    [Test]
    public static void FrozenTagRemovedOnWake()
    {
        EntityWorld world = new EntityWorld();
        Entity a = Spawn(world, RegionA);
        Sync(world, ReadOnlySpan<RegionWake>.Empty, new RegionPos[] { RegionA });
        Assert.True(world.Has<Frozen>(a), "precondition: tagged");

        RegionWake[] woken = { new RegionWake(RegionA, 10) };
        Sync(world, woken, ReadOnlySpan<RegionPos>.Empty);

        Assert.False(world.Has<Frozen>(a), "tag removed when region wakes");
    }

    [Test]
    public static void OtherRegionsAreUnaffected()
    {
        EntityWorld world = new EntityWorld();
        Entity a = Spawn(world, RegionA);
        Entity b = Spawn(world, RegionB);

        Sync(world, ReadOnlySpan<RegionWake>.Empty, new RegionPos[] { RegionA });
        Assert.True(world.Has<Frozen>(a), "A frozen");
        Assert.False(world.Has<Frozen>(b), "B untouched by freezing A");

        Sync(world, new RegionWake[] { new RegionWake(RegionA, 1) }, ReadOnlySpan<RegionPos>.Empty);
        Assert.False(world.Has<Frozen>(a), "A woken");
        Assert.False(world.Has<Frozen>(b), "B untouched by waking A");
    }

    [Test]
    public static void RepeatedSyncIsIdempotent()
    {
        EntityWorld world = new EntityWorld();
        Entity a = Spawn(world, RegionA);
        RegionPos[] frozen = { RegionA };

        Sync(world, ReadOnlySpan<RegionWake>.Empty, frozen);
        CommandBuffer again = new CommandBuffer();
        FrozenSync.Apply(world, again, ReadOnlySpan<RegionWake>.Empty, frozen);
        Assert.Equal(0, again.Count, "second freeze queues no ops");
        again.Playback(world);
        Assert.True(world.Has<Frozen>(a), "still frozen after repeat");

        RegionWake[] woken = { new RegionWake(RegionA, 1) };
        Sync(world, woken, ReadOnlySpan<RegionPos>.Empty);
        CommandBuffer wakeAgain = new CommandBuffer();
        FrozenSync.Apply(world, wakeAgain, woken, ReadOnlySpan<RegionPos>.Empty);
        Assert.Equal(0, wakeAgain.Count, "second wake queues no ops");
    }
}
