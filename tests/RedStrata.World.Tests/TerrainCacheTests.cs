using System;
using System.Diagnostics;
using System.Threading;
using RedStrata.World;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

public sealed class TerrainCacheTests
{
    private static VoxelWorld HillsWorld(ulong seed) =>
        new(WorldLayout.Standard, new MaterialRegistry(), GenerationSupport.BuildHills(seed));

    private static void WaitArea(VoxelWorld world, int cx, int cz)
    {
        TerrainCache cache = world.Terrain!;
        var sw = Stopwatch.StartNew();
        while (!cache.IsAreaReady(cx, cz))
        {
            cache.Pump();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "terrain cache timed out");
            Thread.Sleep(1);
        }
    }

    private static void RequestArea(TerrainCache cache, int cx, int cz)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                Assert.True(cache.Request(cx + dx, cz + dz));
            }
        }
    }

    private static bool SameCell(CellInfo a, CellInfo b) =>
        a.Material == b.Material && a.Fluid == b.Fluid && a.Block == b.Block && a.ObjectId == b.ObjectId;

    private static void AssertColumnMatches(VoxelWorld cached, VoxelWorld plain, int cx, int cz)
    {
        WorldLayout layout = cached.Layout;
        for (int lz = 0; lz < 16; lz++)
        {
            for (int lx = 0; lx < 16; lx++)
            {
                for (int y = layout.MinY - 1; y <= layout.MaxY; y += 1)
                {
                    var p = new Int3(cx * 16 + lx, y, cz * 16 + lz);
                    Assert.True(SameCell(cached.Cell(p), plain.Cell(p)), "cell mismatch at " + p);
                }
            }
        }
    }

    [Test]
    public void CachedCellsMatchGenerator()
    {
        using var jobs = new JobScheduler(2);
        VoxelWorld cached = HillsWorld(42);
        VoxelWorld plain = HillsWorld(42);
        cached.EnableTerrainCache(jobs, 64);
        RequestArea(cached.Terrain!, -1, 2);
        WaitArea(cached, -1, 2);
        Assert.True(cached.Terrain!.IsReady(-1, 2));
        AssertColumnMatches(cached, plain, -1, 2);
    }

    [Test]
    public void EditsStillWinOverCache()
    {
        using var jobs = new JobScheduler(2);
        var registry = new MaterialRegistry();
        var mat = registry.RegisterMaterial("test:edit", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        registry.Freeze();
        var world = new VoxelWorld(WorldLayout.Standard, registry, GenerationSupport.BuildHills(7));
        world.EnableTerrainCache(jobs, 64);
        RequestArea(world.Terrain!, 0, 0);
        WaitArea(world, 0, 0);

        var p = new Int3(3, 20, 5);
        world.SetSpan(p, mat, default);
        Assert.True(world.Cell(p).Material == mat);
        world.SetSpan(p, default, default);
        Assert.True(world.Cell(p).Material.IsAir);
    }

    [Test]
    public void ReleaseDropsAndRerequestWorks()
    {
        using var jobs = new JobScheduler(2);
        VoxelWorld world = HillsWorld(3);
        TerrainCache cache = world.EnableTerrainCache(jobs, 8);
        Assert.True(cache.Request(0, 0));
        cache.Release(0, 0);
        Assert.True(!cache.IsReady(0, 0));
        Assert.True(cache.InFlight == 0);
        Thread.Sleep(200);
        cache.Pump();
        Assert.True(!cache.IsReady(0, 0));
        Assert.True(cache.ReadyCount == 0);

        Assert.True(cache.Request(0, 0));
        var sw = Stopwatch.StartNew();
        while (!cache.IsReady(0, 0))
        {
            cache.Pump();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60));
            Thread.Sleep(1);
        }

        Assert.True(cache.ReadyCount == 1 && cache.InFlight == 0);
    }

    [Test]
    public void RequestBeyondCapacityFails()
    {
        using var jobs = new JobScheduler(1);
        VoxelWorld world = HillsWorld(3);
        TerrainCache cache = world.EnableTerrainCache(jobs, 2);
        Assert.True(cache.Request(0, 0));
        Assert.True(cache.Request(1, 0));
        Assert.True(cache.Request(0, 0)); // already present
        Assert.True(!cache.Request(2, 0));
        cache.Release(1, 0);
        PumpUntil(cache, () => cache.PendingCancelled == 0); // a released queued job holds capacity until consumed
        Assert.True(cache.Request(2, 0));
    }

    [Test]
    public void EnableTwiceThrows()
    {
        using var jobs = new JobScheduler(1);
        VoxelWorld world = HillsWorld(3);
        world.EnableTerrainCache(jobs, 2);
        Assert.Throws<InvalidOperationException>(() => world.EnableTerrainCache(jobs, 2));
    }

    [Test]
    public void ConcurrentColumnsMatchDirectGeneration()
    {
        using var jobs = new JobScheduler(4);
        VoxelWorld world = HillsWorld(99);
        IBaseField field = GenerationSupport.BuildHills(99);
        TerrainCache cache = world.EnableTerrainCache(jobs, 128);
        for (int i = 0; i < 64; i++)
        {
            Assert.True(cache.Request(i % 8 - 4, i / 8 - 4));
        }

        var sw = Stopwatch.StartNew();
        while (cache.ReadyCount < 64)
        {
            cache.Pump();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(120));
            Thread.Sleep(1);
        }

        Assert.True(cache.Failures == 0 && cache.InFlight == 0);
        WorldLayout layout = world.Layout;
        for (int i = 0; i < 64; i++)
        {
            int cx = i % 8 - 4;
            int cz = i / 8 - 4;
            Assert.True(cache.TryGetColumn(cx, cz, out TerrainColumn? column));
            for (int k = 0; k < 400; k++)
            {
                int lx = (k * 7) & 15;
                int lz = (k * 11 + 3) & 15;
                int y = layout.MinY + (k * 37) % layout.Height;
                var s = default(ColumnSample);
                field.SampleColumn(cx * 16 + lx, cz * 16 + lz, ref s);
                Assert.True(column!.MaterialAt(lx, y, lz) == field.MaterialAt(cx * 16 + lx, y, cz * 16 + lz, in s));
                Assert.True(column.FluidAt(lx, y, lz) == field.FluidAt(cx * 16 + lx, y, cz * 16 + lz, in s));
            }
        }
    }

    [Test]
    public void NotReadyColumnFallsBackToGenerator()
    {
        using var jobs = new JobScheduler(1);
        VoxelWorld cached = HillsWorld(5);
        VoxelWorld plain = HillsWorld(5);
        cached.EnableTerrainCache(jobs, 8); // nothing requested
        for (int i = 0; i < 200; i++)
        {
            var p = new Int3(i * 3 - 100, (i * 13) % 200 - 50, i * 5 - 200);
            Assert.True(SameCell(cached.Cell(p), plain.Cell(p)));
        }
    }

    [Test]
    public void SectionsAboveTerrainAreUniform()
    {
        using var jobs = new JobScheduler(1);
        VoxelWorld world = HillsWorld(11);
        world.EnableTerrainCache(jobs, 8);
        world.Terrain!.Request(0, 0);
        var sw = Stopwatch.StartNew();
        TerrainColumn? column;
        while (!world.Terrain.TryGetColumn(0, 0, out column))
        {
            world.Terrain.Pump();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60));
            Thread.Sleep(1);
        }

        Assert.True(column!.NonUniformSections < column.SectionCount);
        Assert.True(column.NonUniformSections > 0);
        Assert.True(column.ArrayBytes < column.SectionCount * 4096 * 4);
    }

    private sealed class ProbeField : IBaseField
    {
        private readonly IBaseField _inner;
        public readonly ManualResetEventSlim Gate = new(true);
        public readonly ManualResetEventSlim Entered = new(false);
        public bool Throw;
        public int Calls;

        public ProbeField(IBaseField inner) => _inner = inner;

        public GeneratorKey Key => _inner.Key;

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            Interlocked.Increment(ref Calls);
            Entered.Set();
            Gate.Wait();
            if (Throw)
            {
                throw new InvalidOperationException("boom");
            }

            _inner.SampleColumn(x, z, ref sample);
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => _inner.MaterialAt(x, y, z, in sample);

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => _inner.FluidAt(x, y, z, in sample);
    }

    private static void PumpUntil(TerrainCache cache, Func<bool> done)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            cache.Pump();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "timed out");
            Thread.Sleep(1);
        }
    }

    [Test]
    public void ReleasedQueuedJobsDoNotGenerate()
    {
        using var jobs = new JobScheduler(1);
        var baselineField = new ProbeField(GenerationSupport.BuildHills(3));
        using (var baseline = new TerrainCache(baselineField, WorldLayout.Standard, jobs, 4))
        {
            baseline.Request(0, 0);
            PumpUntil(baseline, () => baseline.IsReady(0, 0));
        }

        int perColumn = baselineField.Calls;
        var field = new ProbeField(GenerationSupport.BuildHills(3));
        field.Gate.Reset();
        using var cache = new TerrainCache(field, WorldLayout.Standard, jobs, 64);
        for (int i = 0; i < 40; i++)
        {
            Assert.True(cache.Request(i, 100));
        }

        Assert.True(field.Entered.Wait(TimeSpan.FromSeconds(30)));
        for (int i = 0; i < 40; i++)
        {
            cache.Release(i, 100);
        }

        field.Gate.Set();
        Assert.True(cache.Request(500, 500));
        PumpUntil(cache, () => cache.IsReady(500, 500) && cache.PendingCancelled == 0);
        Assert.True(field.Calls <= perColumn * 3, "released jobs generated: " + field.Calls + " vs " + perColumn);
        Assert.Equal(0, cache.InFlight);
    }

    [Test]
    public void CancelledJobsCountTowardCapacity()
    {
        using var jobs = new JobScheduler(1);
        var field = new ProbeField(GenerationSupport.BuildHills(4));
        field.Gate.Reset();
        using var cache = new TerrainCache(field, WorldLayout.Standard, jobs, 4);
        for (int i = 0; i < 4; i++)
        {
            Assert.True(cache.Request(i, 0));
        }

        Assert.True(!cache.Request(9, 9));
        Assert.True(field.Entered.Wait(TimeSpan.FromSeconds(30)));
        for (int i = 0; i < 4; i++)
        {
            cache.Release(i, 0);
        }

        Assert.Equal(4, cache.PendingCancelled);
        Assert.Equal(0, cache.InFlight);
        Assert.True(!cache.Request(9, 9)); // cancelled jobs still hold capacity
        field.Gate.Set();
        PumpUntil(cache, () => cache.PendingCancelled == 0);
        Assert.True(cache.Request(9, 9));
        PumpUntil(cache, () => cache.IsReady(9, 9));
    }

    [Test]
    public void StaleResultAfterReRequestIsRejected()
    {
        using var jobs = new JobScheduler(1);
        var field = new ProbeField(GenerationSupport.BuildHills(6));
        field.Gate.Reset();
        using var cache = new TerrainCache(field, WorldLayout.Standard, jobs, 8);
        cache.Request(1, 1);
        Assert.True(field.Entered.Wait(TimeSpan.FromSeconds(30)));
        cache.Release(1, 1);
        cache.Request(1, 1);
        field.Gate.Set();
        PumpUntil(cache, () => cache.IsReady(1, 1) && cache.PendingCancelled == 0);
        Assert.Equal(1, cache.ReadyCount);
        Assert.Equal(0, cache.InFlight);
    }

    [Test]
    public void FailingColumnIsRetriedOnlyAfterBackoff()
    {
        using var jobs = new JobScheduler(1);
        var field = new ProbeField(GenerationSupport.BuildHills(8)) { Throw = true };
        using var cache = new TerrainCache(field, WorldLayout.Standard, jobs, 4);
        Assert.True(cache.Request(0, 0));
        int consumed = 0;
        var sw = Stopwatch.StartNew();
        while (consumed == 0)
        {
            consumed = cache.Pump();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
            Thread.Sleep(1);
        }

        Assert.Equal(1, cache.Failures);
        for (int i = 0; i < 20; i++)
        {
            Assert.True(cache.Request(0, 0)); // still requested, but no re-queue yet
        }

        Thread.Sleep(50);
        Assert.Equal(1, cache.Failures);
        for (int i = 0; i < TerrainCache.FailureBackoffPumps; i++)
        {
            cache.Pump();
        }

        Assert.True(cache.Request(0, 0));
        sw.Restart();
        while (cache.Failures < 2)
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
            Thread.Sleep(1);
        }

        field.Throw = false;
        PumpUntil(cache, () => cache.InFlight == 1 && cache.Pump() >= 0 && cache.Failures == 2);
        for (int i = 0; i < TerrainCache.FailureBackoffPumps; i++)
        {
            cache.Pump();
        }

        Assert.True(cache.Request(0, 0));
        PumpUntil(cache, () => cache.IsReady(0, 0));
    }

    [Test(Category = "slow")]
    public void Benchmark()
    {
        using var jobs = new JobScheduler(2);
        VoxelWorld cached = HillsWorld(1);
        VoxelWorld plain = HillsWorld(1);
        TerrainCache cache = cached.EnableTerrainCache(jobs, 16);
        var sw = Stopwatch.StartNew();
        cache.Request(0, 0);
        while (!cache.IsReady(0, 0))
        {
            cache.Pump();
            Thread.Sleep(1);
        }

        Console.WriteLine("column gen ms: " + sw.Elapsed.TotalMilliseconds);
        cache.TryGetColumn(0, 0, out TerrainColumn? col);
        Console.WriteLine("column bytes: " + col!.ArrayBytes + " nonuniform " + col.NonUniformSections + "/" + col.SectionCount);
        long sum = 0;
        sw.Restart();
        for (int i = 0; i < 1_000_000; i++)
        {
            sum += cached.Cell(new Int3(i & 15, -64 + ((i >> 4) % 256), (i >> 12) & 15)).Material.Value;
        }

        Console.WriteLine("1M cached reads ms: " + sw.Elapsed.TotalMilliseconds + " (" + sum + ")");
        sum = 0;
        sw.Restart();
        for (int i = 0; i < 1_000_000; i++)
        {
            sum += plain.Cell(new Int3(i & 15, -64 + ((i >> 4) % 256), (i >> 12) & 15)).Material.Value;
        }

        Console.WriteLine("1M uncached reads ms: " + sw.Elapsed.TotalMilliseconds + " (" + sum + ")");
    }
}
