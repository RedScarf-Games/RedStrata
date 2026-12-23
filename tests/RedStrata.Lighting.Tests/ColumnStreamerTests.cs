using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

public sealed class ColumnStreamerTests
{
    [Test]
    public void HeadlessWorldIsLitAndAShaftGetsSkyLight()
    {
        foreach (bool terrain in new[] { true, false })
        {
            using var s = new Stage(terrain);
            Assert.Null(s.Streamer.Light);
            Assert.False(s.Streamer.TryGetLight(new Int3(8, 30, 8), out _, out _));
            s.Streamer.EnableLight(s.Lamps);
            s.Settle();
            for (int z = -2; z <= 2; z++)
            {
                for (int x = -2; x <= 2; x++)
                {
                    Assert.True(s.Streamer.IsReady(x, z));
                }
            }

            Check(s, new Int3(8, 30, 8), 15, 0);
            Check(s, new Int3(8, 100, 8), 15, 0);
            Check(s, new Int3(8, -100, 8), 0, 0);
            Check(s, new Int3(8, -10, 8), 0, 0);
            Assert.False(s.Streamer.TryGetLight(new Int3(500, 30, 8), out int sky, out int block));
            Assert.Equal((0, 0), (sky, block));

            for (int y = 9; y >= -10; y--)
            {
                s.Voxels.Excavate(new Int3(8, y, 8));
            }

            s.Voxels.Fill(new Int3(9, -5, 8), s.Lamp);
            s.Settle();
            Check(s, new Int3(8, -10, 8), 15, 8);
            s.CheckLight();
        }

        static void Check(Stage s, Int3 cell, int sky, int block)
        {
            Assert.True(s.Streamer.TryGetLight(cell, out int foundSky, out int foundBlock));
            Assert.Equal((sky, block), (foundSky, foundBlock));
        }
    }

    [Test]
    public void NothingHappensUntilLightIsEnabled()
    {
        using var s = new Stage();
        s.Streamer.Pump(5);
        s.Streamer.PumpVisits(1000);
        Assert.Equal((0, 0, 0), (s.Streamer.ColumnCount, s.Voxels.Terrain!.InFlight, s.Voxels.Terrain.ReadyCount));
        s.Streamer.EnableLight(s.Lamps);
        Assert.Throws<InvalidOperationException>(() => s.Streamer.EnableLight(s.Lamps));
        s.Settle();
        Assert.Equal(49, s.Streamer.Light!.ColumnCount);
        s.Streamer.Dispose();
        s.Streamer.Dispose();
        s.Streamer.InvalidateColumn(0, 0);
        Assert.Equal(0, s.Voxels.Terrain.ReadyCount + s.Voxels.Terrain.InFlight);
        Assert.Throws<ObjectDisposedException>(() => s.Streamer.Pump(1));
        s.Voxels.Fill(new Int3(8, 30, 8), s.Lamp); // not heard any more
    }

    [Test]
    public void ArgumentsAreChecked()
    {
        using var s = new Stage(capacity: 81); // 9 x 9 columns: exactly enough for a radius of 2
        Assert.Throws<ArgumentException>(() => new ColumnStreamer(s.Voxels, s.Jobs, Loaded, 3));
        using (var attached = new ColumnStreamer(s.Voxels, null, Loaded, 32))
        {
            Assert.Equal((32, 32), (attached.Radius, attached.MaxRadius));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new ColumnStreamer(s.Voxels, null, Loaded, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColumnStreamer(s.Voxels, null, Loaded, 33));
        Assert.Throws<ArgumentNullException>(() => new ColumnStreamer(null!, null, Loaded, 4));
        Assert.Throws<ArgumentNullException>(() => new ColumnStreamer(s.Voxels, null, null!, 4));
        Assert.Throws<ArgumentNullException>(() => s.Streamer.EnableLight(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.Radius = 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.Radius = 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.Pump(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.Pump(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.PumpVisits(-1));

        static bool Loaded(int cx, int cz) => true;
    }

    [Test]
    public void RadiusCanChange()
    {
        using var s = new Stage(maxRadius: 5);
        s.Streamer.Radius = 2;
        s.Streamer.EnableLight(s.Lamps);
        s.Settle();
        Assert.False(s.Streamer.IsReady(5, 0));
        s.Streamer.Radius = 5;
        s.Settle();
        Assert.True(s.Streamer.IsReady(5, -5));
        s.CheckLight();
        s.Streamer.Radius = 2;
        s.Settle();
        Assert.False(s.Streamer.IsReady(6, 0));
        s.CheckLight();
    }

    [Test]
    public void ColumnsThatAreNotLoadedStayDark()
    {
        using var s = new Stage();
        bool loaded = false;
        s.Loaded = (x, z) => loaded || (x, z) != (1, 1);
        s.Streamer.EnableLight(s.Lamps);
        s.Settle();
        Assert.False(s.Streamer.IsReady(1, 1));
        Assert.True(s.Streamer.IsReady(2, 2));
        loaded = true;
        s.Settle();
        Assert.True(s.Streamer.IsReady(1, 1));
        s.CheckLight();
    }

    [Test]
    public void SeveralFocusesAreKept()
    {
        using var s = new Stage(terrain: false);
        s.Streamer.EnableLight(s.Lamps);
        var places = new[] { new Double3(8, 10, 8), new Double3(1000, 10, 8), new Double3(30, 10, 8), new Double3(9, 99, 9) };
        s.Settle(places);
        Assert.Equal(3, s.Streamer.Focuses.Count, "two are in one chunk");
        Assert.Equal((7 * 8) + 49, s.Streamer.Light!.ColumnCount);
        Assert.True(s.Streamer.IsReady(0, 0) && s.Streamer.IsReady(62, 0) && s.Streamer.IsReady(3, 0));

        // What is not finite is ignored; nowhere at all drops everything.
        s.Settle([new Double3(double.NaN, 0, 0)]);
        Assert.Equal(3, s.Streamer.Focuses.Count);
        s.Settle([new Double3(double.PositiveInfinity, 0, 0), places[1]]);
        Assert.Equal((49, true), (s.Streamer.Light.ColumnCount, s.Streamer.IsReady(62, 0)));
        s.Settle(ReadOnlySpan<Double3>.Empty);
        Assert.Equal((0, 0), (s.Streamer.Light.ColumnCount, s.Streamer.ColumnCount));
        s.Settle([new Double3(1e30, 0, -1e30)]);
        s.Settle(places);
        s.CheckLight();
    }

    [Test]
    public void LightIsKnownOnlyWhenTheNeighboursAreSolved()
    {
        using var s = new Stage(terrain: false);
        var beside = new Int3(15, 20, 8);
        s.Voxels.Fill(new Int3(16, 20, 8), s.Lamp);
        s.Voxels.Fill(new Int3(64, 20, 8), s.Lamp); // out of reach of the light
        s.Loaded = (x, z) => (x, z) != (1, 0);
        s.Streamer.EnableLight(s.Lamps);
        s.Settle();
        Assert.True(s.Streamer.IsReady(0, 0));
        Assert.False(s.Streamer.TryGetLight(beside, out _, out _));
        s.Loaded = (_, _) => true;
        s.Settle();
        Assert.True(s.Streamer.TryGetLight(beside, out _, out int block));
        Assert.Equal(13, block);
        Assert.True(s.Streamer.IsReady(3, 0));
        Assert.False(s.Streamer.TryGetLight(new Int3(63, 20, 8), out _, out _));
    }

    [Test]
    public void FocusesShareACacheThatIsTooSmall()
    {
        using var s = new Stage(capacity: 100); // 81 columns for one focus
        s.Streamer.EnableLight(s.Lamps);
        s.Settle(new Double3(8, 10, 8));
        Assert.Equal(0, s.Log.Count);
        var places = new List<Double3> { new(8, 10, 8) };
        for (int count = 2; count <= 4; count++)
        {
            places.Add(new Double3(count * 1000, 10, 8));
            s.Streamer.SetFocus(places.ToArray());
            Rest();
            foreach ((int cx, int cz) in s.Streamer.Focuses)
            {
                for (int i = 0; i < 9; i++)
                {
                    Assert.True(s.Streamer.IsReady(cx + (i % 3) - 1, cz + (i / 3) - 1), $"{count} focuses, {i} beside {cx}");
                }
            }

            // It has come to rest: nothing is generated over and over.
            int samples = s.Samples;
            for (int i = 0; i < 100; i++)
            {
                s.Streamer.PumpVisits(100_000);
            }

            Rest();
            Assert.Equal(samples, s.Samples);
            Assert.Equal(count - 1, s.Log.Count);
        }

        s.Settle(new Double3(8, 10, 8));
        s.CheckLight();

        void Rest()
        {
            for (int quiet = 0; quiet < 20; quiet++)
            {
                s.Streamer.PumpVisits(100_000);
                Thread.Sleep(1);
                if (s.Voxels.Terrain!.InFlight + s.Voxels.Terrain.PendingCancelled > 0)
                {
                    quiet = 0;
                }
            }
        }
    }

    [Test]
    public void ChunksThatAreLoadedAgainNeedInvalidateColumn()
    {
        using var s = new Stage(terrain: false);
        bool loaded = true;
        s.Loaded = (x, z) => loaded || (x, z) != (1, 1);
        s.Streamer.EnableLight(s.Lamps);
        s.Settle();
        loaded = false;
        s.Voxels.SetColumn(20, 20, [TerrainSpan.Make(-32, 6, s.Rock, default), TerrainSpan.Make(20, 21, s.Lamp, default)]);
        s.Streamer.InvalidateColumn(1, 1);
        s.Settle();
        Assert.False(s.Streamer.IsReady(1, 1));
        loaded = true;
        s.Streamer.InvalidateColumn(1, 1);
        s.Settle();
        s.CheckLight();
    }

    [Test]
    public void LampRemovedOutOfSightLeavesNoLight()
    {
        using var s = new Stage();
        var lamp = new Int3(48, 12, 8);
        s.Voxels.Fill(lamp, s.Lamp);
        s.Streamer.EnableLight(s.Lamps);
        s.Settle(new Double3(8, 10, 8));
        Assert.True(s.Streamer.TryGetLight(new Int3(47, 12, 8), out _, out int block));
        Assert.Equal(13, block);

        // Column 3 loses its light, column 2 keeps what came from there.
        s.Settle(new Double3(-40, 10, 8));
        Assert.False(s.Streamer.IsReady(3, 0));
        Assert.True(s.Streamer.IsReady(2, 0));
        s.Voxels.Excavate(lamp);
        s.Settle(new Double3(8, 10, 8));
        s.CheckLight();
    }

    [Test]
    public void LampRemovedWhileItsSurroundingsAreDropped()
    {
        using var s = new Stage();
        var lamps = new[] { new Int3(-1, 12, 8), new Int3(20, 12, 8), new Int3(50, 12, 8) };
        foreach (Int3 lamp in lamps)
        {
            s.Voxels.Fill(lamp, s.Lamp);
        }

        s.Streamer.EnableLight(s.Lamps);
        s.Settle(new Double3(8, 10, 8));
        s.Voxels.Excavate(lamps[0]);
        s.Voxels.Excavate(lamps[1]);
        s.Streamer.InvalidateColumn(-2, 0);
        s.Settle(new Double3(8, 10, 8));
        s.CheckLight();

        s.Voxels.Excavate(lamps[2]);
        s.Streamer.SetFocus([new Double3(-40, 10, 8)]);
        s.Streamer.PumpVisits(1);
        s.Settle(new Double3(8, 10, 8));
        s.CheckLight();
    }

    [Test]
    public void ColumnEditsUpdateTheLight()
    {
        using var s = new Stage();
        s.Streamer.EnableLight(s.Lamps);
        s.Settle();
        s.Voxels.SetColumn(15, 15, [TerrainSpan.Make(-32, -30, s.Rock, default), TerrainSpan.Make(20, 21, s.Lamp, default)]);
        Assert.False(s.Streamer.IsSettled);
        Assert.True(s.Streamer.IsReady(0, 0), "the old light stays until the new one is there");
        s.Settle();
        s.CheckLight();
        s.Voxels.RevertColumn(15, 15);
        s.Settle();
        s.CheckLight();
        s.Streamer.InvalidateColumn(0, 0);
        Assert.False(s.Streamer.IsReady(1, 1));
        s.Settle();
        s.CheckLight();
        s.Streamer.InvalidateColumn(int.MaxValue, int.MinValue);
        s.Settle();
    }

    [Test]
    public void ListOfChangedSectionsDoesNotGrow()
    {
        using var s = new Stage(terrain: false);
        s.Streamer.EnableLight(s.Lamps);
        for (int i = 0; i < 40; i++)
        {
            s.Streamer.SetFocus([new Double3(i * 16, 10, 8)]);
            s.Streamer.PumpVisits(200_000);
            Assert.Equal(0, s.Streamer.Light!.UndrainedCount);
        }
    }

    [Test]
    public void ThrowingLightDelegateDoesNotStopTheLight()
    {
        using var s = new Stage(terrain: false);
        s.Voxels.Fill(new Int3(8, 12, 8), s.Lamp);
        s.Voxels.Fill(new Int3(24, 12, 8), s.Lamp);
        MaterialId lamp = s.Lamp;
        LightPropsResolver flags = MaterialLight.FromFlags(s.Materials);
        s.Streamer.EnableLight((in CellInfo c) => c.Material == lamp ? throw new InvalidOperationException("test") : flags(in c));
        s.Settle();
        Assert.Equal(1, s.Log.Count);
        s.CheckLight(flags); // a lamp is clear there too
    }

    [Test]
    public void OpaqueMaterialsBlockLight()
    {
        using var s = new Stage(terrain: false);
        LightPropsResolver light = MaterialLight.FromFlags(s.Materials);
        Assert.Equal(new LightProps(0, 15), light(new CellInfo(s.Rock, default, default, 0)));
        Assert.Equal(new LightProps(0, 0), light(new CellInfo(s.Lamp, default, default, 0)));
        MaterialId loam = s.Materials.RegisterMaterial("t:loam", MaterialFlags.Solid | MaterialFlags.Layered);
        Assert.Equal(new LightProps(0, 15), light(new CellInfo(loam, default, default, 0)));
        Assert.Equal(new LightProps(0, 0), light(default));
        Assert.Equal(new LightProps(0, 0), light(new CellInfo(new MaterialId(999), default, default, 0)));
        Assert.Throws<ArgumentNullException>(() => MaterialLight.FromFlags(null!));
    }

    [Test]
    public void SettledStreamerAllocatesNothing()
    {
        using var s = new Stage();
        s.Streamer.EnableLight(s.Lamps);
        var places = new Double3[2];
        s.Settle(new Double3(8, 10, 8), new Double3(9, 10, 40));
        using (NoGcScope.Enter())
        {
            Run(100);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Run(1000);
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        void Run(int count)
        {
            for (int i = 0; i < count; i++)
            {
                places[0] = new Double3(8 + (i % 5), 10, 8);
                places[1] = new Double3(9, 10, 40 + (i % 5));
                s.Streamer.SetFocus(places);
                s.Streamer.PumpVisits(1000);
                s.Streamer.Pump(1);
                s.Streamer.TryGetLight(new Int3(i % 16, 10, 8), out _, out _);
            }
        }
    }

    [Test]
    public void MovingAllocatesNothing()
    {
        using var s = new Stage(terrain: false);
        s.Streamer.EnableLight(s.Lamps);
        var place = new Double3[1];
        using (NoGcScope.Enter())
        {
            Walk();
            Walk();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Walk();
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        void Walk()
        {
            for (int step = 0; step < 24; step++)
            {
                place[0] = new Double3(8 + (16 * Math.Min(step, 24 - step)), 10, 8);
                s.Streamer.SetFocus(place);
                for (int i = 0; i < 12; i++)
                {
                    s.Streamer.PumpVisits(20_000);
                }
            }
        }
    }

    [Test]
    public void LightGetsOneSliceWhenTheTimeOfThePumpIsUsedUp()
    {
        int[] calls = new int[2];
        for (int run = 0; run < 2; run++)
        {
            using var s = new Stage(terrain: false);
            bool slow = run == 0;
            s.Loaded = (_, _) =>
            {
                if (slow)
                {
                    Thread.Sleep(30);
                    slow = false;
                }

                return true;
            };
            int counted = run;
            s.Streamer.EnableLight((in CellInfo c) =>
            {
                calls[counted]++;
                return s.Lamps(in c);
            });
            if (run == 0) s.Streamer.Pump(20); else s.Streamer.PumpVisits(ColumnStreamer.LightSlice);
        }

        Assert.True(calls[0] > 0);
        Assert.Equal(calls[1], calls[0]);
    }

    [Test(Category = "slow")]
    public void EverythingAtOnceEndsCurrent()
    {
        foreach (int workers in new[] { 0, 1, 2, JobScheduler.DefaultWorkerCount })
        {
            int seed = workers + 1;
            using var s = new Stage(terrain: workers > 0, maxRadius: 3, workers: Math.Max(workers, 1));
            s.Streamer.EnableLight(s.Lamps);
            s.Streamer.LeaveMs = seed % 2;
            var random = new Random(seed);
            var places = new List<Double3> { new(8, 10, 8) };
            for (int i = 0; i < 1200; i++)
            {
                Double3 near = places[random.Next(places.Count)];
                (int x, int z) = ((int)near.X + random.Next(-90, 90), (int)near.Z + random.Next(-90, 90));
                switch (random.Next(10))
                {
                    case < 4:
                        s.Voxels.Fill(new Int3(x, random.Next(-32, 32), z), random.Next(3) switch { 0 => s.Lamp, 1 => s.Leaves, _ => s.Rock });
                        break;
                    case < 8:
                        s.Voxels.Excavate(new Int3(x, random.Next(-12, 12), z));
                        break;
                    case 8 when random.Next(8) == 0:
                        s.Voxels.RevertColumn(x, z);
                        break;
                    case 9 when random.Next(4) == 0:
                        int at = random.Next(places.Count);
                        places[at] += new Double3(random.Next(-60, 60), 0, random.Next(8) == 0 ? 900 * (1 - (2 * (i & 1))) : random.Next(-20, 20));
                        if (random.Next(5) == 0) places.Add(places[at] + new Double3(random.Next(-200, 200), 0, 0));
                        if (places.Count > 3) places.RemoveAt(0);
                        if (random.Next(6) == 0) s.Streamer.Radius = 5 - s.Streamer.Radius;
                        break;
                }

                if (i % 4 == 0)
                {
                    s.Streamer.SetFocus(places.ToArray());
                    if (random.Next(2) == 0) s.Streamer.Pump(0); else s.Streamer.PumpVisits(random.Next(3000));
                }

                if (i % 400 == 399)
                {
                    s.Settle(places.ToArray());
                    s.CheckLight();
                }
            }
        }
    }

    /// <summary>Bumpy rock up to 9 metres.</summary>
    private sealed class Ground(MaterialId rock) : IBaseField
    {
        private int _samples;

        /// <summary>Columns of cells that were generated.</summary>
        public int Samples => Volatile.Read(ref _samples);

        public GeneratorKey Key => new("test:streamer", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            Interlocked.Increment(ref _samples);
            sample.Clear();
            sample.Surface = Fixed.FromCells(Height(x, z));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
            y < Height(x, z) && !IsTunnel(x, y, z) ? rock : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;

        // Tunnels along x at two depths, and shafts that reach some of them.
        private static bool IsTunnel(int x, int y, int z) =>
            (y is >= -20 and < -17 && (z & 15) is 3 or 4) || (y is >= -9 and < -7 && (z & 31) > 25) || (y > -20 && (x & 31, z & 15) == (9, 3));

        private static int Height(int x, int z) => 4 + (((x * 7) ^ (z * 3)) & 3) + ((x >> 3) & 3);
    }

    private sealed class Stage : IDisposable, ILogSink
    {
        private static readonly WorldLayout Layout = new(-32, 32);

        private readonly Ground _ground;

        public Stage(bool terrain = true, int capacity = 2048, int maxRadius = 2, int workers = 2)
        {
            Materials = new MaterialRegistry();
            Rock = Materials.RegisterMaterial("t:rock", MaterialFlags.Solid | MaterialFlags.Opaque);
            Lamp = Materials.RegisterMaterial("t:lamp", MaterialFlags.Solid);
            Leaves = Materials.RegisterMaterial("t:leaves", MaterialFlags.Solid);
            Jobs = new JobScheduler(workers);
            Voxels = new VoxelWorld(Layout, Materials, _ground = new Ground(Rock));
            if (terrain)
            {
                Voxels.EnableTerrainCache(Jobs, capacity);
            }

            (MaterialId lamp, MaterialId leaves) = (Lamp, Leaves);
            LightPropsResolver flags = MaterialLight.FromFlags(Materials);
            Lamps = (in CellInfo c) => c.Material == lamp ? new LightProps(14, 0) : c.Material == leaves ? new LightProps(0, 3) : flags(in c);
            Streamer = new ColumnStreamer(Voxels, terrain ? Jobs : null, (x, z) => Loaded(x, z), maxRadius, new Logger(this, "test"));
            Streamer.SetFocus([new Double3(8, 10, 8)]);
        }

        public MaterialRegistry Materials { get; }

        public MaterialId Rock { get; }

        public MaterialId Lamp { get; }

        /// <summary>Takes 3 levels of light away.</summary>
        public MaterialId Leaves { get; }

        public JobScheduler Jobs { get; }

        public VoxelWorld Voxels { get; }

        public LightPropsResolver Lamps { get; }

        public ColumnStreamer Streamer { get; }

        /// <summary>Columns of cells that were generated.</summary>
        public int Samples => _ground.Samples;

        public Func<int, int, bool> Loaded { get; set; } = (_, _) => true;

        public ConcurrentQueue<string> Log { get; } = new();

        public void Write(LogLevel level, string category, string message, Exception? error) => Log.Enqueue(message);

        /// <summary>
        /// Pumps until every loaded column around the focuses, and with light the ring around them, is ready and nothing is left
        /// to do.
        /// </summary>
        public void Settle(params Double3[] focuses)
        {
            if (focuses.Length > 0)
            {
                Streamer.SetFocus(focuses);
            }

            SettleNow();
        }

        public void Settle(ReadOnlySpan<Double3> focuses)
        {
            Streamer.SetFocus(focuses);
            SettleNow();
        }

        /// <summary>The light in reach equals what the old solver makes of a larger area from scratch.</summary>
        public void CheckLight(LightPropsResolver? light = null)
        {
            Assert.Equal(0, Streamer.Light!.OverflowCount);
            var fresh = new ReferenceLightField(Voxels, Layout, light ?? Lamps, new LightSettings());
            foreach ((int cx, int cz) in Streamer.Focuses)
            {
                ForEach(cx, cz, Streamer.Radius + 2, fresh.RequestColumn);
            }

            while (fresh.Process(1 << 20) > 0)
            {
            }

            foreach ((int cx, int cz) in Streamer.Focuses)
            {
                ForEach(cx, cz, Streamer.Radius, (x, z) =>
                {
                    for (int i = 0; i < 256 * Layout.Height; i++)
                    {
                        var cell = new Int3((x * 16) + (i & 15), Layout.MinY + (i >> 8), (z * 16) + ((i >> 4) & 15));
                        Assert.True(Streamer.TryGetLight(cell, out int sky, out int block), "not lit");
                        Assert.True(fresh.LightAt(cell) == (sky | (block << 4)), $"light at {cell}");
                    }
                });
            }
        }

        public void Dispose()
        {
            Streamer.Dispose();
            Jobs.Dispose();
        }

        private static void ForEach(int cx, int cz, int radius, Action<int, int> action)
        {
            for (int z = cz - radius; z <= cz + radius; z++)
            {
                for (int x = cx - radius; x <= cx + radius; x++)
                {
                    action(x, z);
                }
            }
        }

        private void SettleNow()
        {
            long start = Stopwatch.GetTimestamp();
            bool ready;
            do
            {
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, "not settled");
                Streamer.PumpVisits(100_000);
                Thread.Yield();
                ready = Streamer.IsSettled;
                int reach = Streamer.Radius + (Streamer.Light is null ? 0 : 1);
                foreach ((int cx, int cz) in Streamer.Focuses)
                {
                    ForEach(cx, cz, reach, (x, z) => ready &= !Loaded(x, z) || Streamer.IsReady(x, z));
                }
            }
            while (!ready);
        }
    }
}
