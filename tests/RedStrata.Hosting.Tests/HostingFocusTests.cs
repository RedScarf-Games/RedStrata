using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary><see cref="HostedWorld.SetFocus(IReadOnlyList{Double3})"/> buffer reuse.</summary>
public static class HostingFocusTests
{
    private static readonly Double3 Near = new(1, 5, 1);
    private static readonly Double3 Far = new(100000, 0, 100000);

    [Test]
    public static void SetFocusDoesNotAllocateAfterWarmup()
    {
        WithWorld(world =>
        {
            var list = new List<Double3> { Near, Far, Near };
            var array = new[] { Far, Near };
            using NoGcScope scope = NoGcScope.Enter();
            world.SetFocus(list);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                world.SetFocus(list);
                world.SetFocus(array);
                world.SetFocus(array.AsSpan(0, 1));
                world.SetFocus([Near, Far]);
                world.SetFocus(ReadOnlySpan<Double3>.Empty);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, allocated);
        });
    }

    [Test]
    public static void ViewersBeyondTheCurrentCountAreIgnored()
    {
        WithWorld(world =>
        {
            RegionPos farRegion = WorldLayout.RegionOfCell(100000, 100000);
            world.SetFocus(new List<Double3> { Near, Far });
            world.SetFocus(new List<Double3> { Near });
            for (int i = 0; i < 10; i++)
            {
                world.Tick();
            }

            Assert.True(world.IsRegionResident(WorldLayout.RegionOfCell(1, 1)));
            Assert.False(world.IsRegionResident(farRegion), "a stale viewer loaded its region");

            world.SetFocus([Near, Far]);
            for (int i = 0; i < 10; i++)
            {
                world.Tick();
            }

            Assert.True(world.IsRegionResident(farRegion), "a viewer added after shrinking was ignored");
        });
    }

    [Test]
    public static void SetFocusRejectsNull()
    {
        WithWorld(world =>
        {
            Assert.Throws<ArgumentNullException>(() => world.SetFocus((Double3[])null!));
            Assert.Throws<ArgumentNullException>(() => world.SetFocus((List<Double3>)null!));
            Assert.Throws<ArgumentNullException>(() => world.SetFocus(null!));
        });
    }

    private static void WithWorld(Action<HostedWorld> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-focus-" + Guid.NewGuid().ToString("N"));
        try
        {
            var materials = new MaterialRegistry();
            materials.Freeze();
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            using var world = new HostedWorld(options);
            body(world);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
