using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

/// <summary>What happens to a column while a worker solves it. The light delegate holds the worker until the test lets it go.</summary>
public sealed class LightJobsTests
{
    [Test]
    public void ColumnsAreSolvedOnWorkers()
    {
        using var s = new Stage();
        s.Request();
        s.Finish();
        s.Compare();
        Assert.True(s.CallsOnWorkers > 0);
        Assert.Equal(0, s.Log.Count);
        Assert.Equal(0, s.Field.Jobs!.Unfinished);
    }

    [Test]
    public void EditsWhileAColumnIsSolved()
    {
        using var s = new Stage();
        s.Hold();
        s.World.Fill(new Int3(-15, 12, -15), s.Lamp);
        s.World.Excavate(new Int3(-1, 4, -8)); // a lamp of the world, on the border to the next column
        Assert.Equal(0, s.Field.Process(1000));
        Assert.False(s.Field.IsSettled);
        s.LetGo();
        s.Finish();
        s.Compare();
    }

    [Test]
    public void ManyEditsWhileAColumnIsSolved()
    {
        using var s = new Stage();
        s.Hold();
        for (int i = 0; i < 700; i++)
        {
            s.World.Fill(new Int3(-16 + (i & 15), 14 + (i >> 8), -16 + ((i >> 4) & 15)), i == 650 ? s.Lamp : s.Rock);
            if (i % 100 == 0)
            {
                s.Field.Process(1000);
            }
        }

        s.LetGo();
        s.Finish();
        s.Compare();
    }

    [Test]
    public void ColumnDroppedAndRequestedAgainWhileItIsSolved()
    {
        using var s = new Stage();
        s.Field.RequestColumn(-1, -1);
        s.Field.ReleaseColumn(-1, -1);
        s.Hold();
        Assert.Equal(4, s.Field.SolvingCount, "a column is solved twice");
        for (int i = 0; i < 40; i++) // more often than there are slots
        {
            s.Field.ReleaseColumn(-1, -1);
            s.World.SetColumn(-8, -8, [TerrainSpan.Make(-32, (i & 15) - 10, s.Rock, default)]); // raises no event
            s.Field.RequestColumn(-1, -1);
            s.Field.Process(1000);
        }

        s.LetGo();
        s.Finish();
        s.Compare();
    }

    [Test]
    public void ClearedWhileColumnsAreSolved()
    {
        using var s = new Stage();
        s.Hold();
        s.Field.Clear();
        Assert.True(s.Field.IsSettled);
        s.World.SetColumn(-8, -8, [TerrainSpan.Make(-32, 20, s.Rock, default)]);
        s.LetGo();
        s.Request();
        s.Finish();
        s.Compare();
    }

    [Test]
    public void FailedJobIsMadeUpFor()
    {
        using var s = new Stage();
        s.FailOnWorkers = true;
        s.Request();
        s.Finish();
        s.Compare();
        Assert.Equal(1, s.Log.Count); // of 4 failures
    }

    [Test]
    public void ColumnWithoutTerrainIsSolvedHere()
    {
        using var s = new Stage();
        s.World.Terrain!.Release(-1, -1);
        s.Held = true;
        s.Field.RequestColumn(0, 0);
        s.Field.Process(1000);
        s.Wait(() => s.Holding);
        s.Request();
        s.Wait(() =>
        {
            s.Field.Process(20_000);
            return s.Field.IsColumnLit(-1, -1);
        });
        s.LetGo();
        s.Finish();
        s.Compare();
    }

    [Test]
    public void StartCountsWhatIsCopied()
    {
        using var s = new Stage();
        s.Held = true;
        s.Field.RequestColumn(-1, -1);
        Assert.Equal(VoxelLightField.StartVisits, s.Field.Process(1));
        for (int i = 0; i < 256; i++)
        {
            s.World.Fill(new Int3(i & 15, 12, i >> 4), s.Rock);
        }

        s.Field.RequestColumn(0, 0);
        Assert.True(s.Field.Process(1) >= VoxelLightField.StartVisits + (256 * 8 / 128));
    }

    [Test]
    public void FewSlotsAreCreatedPerPump()
    {
        using var s = new Stage();
        TerrainCache terrain = s.World.Terrain!;
        for (int i = 0; i < 81; i++)
        {
            terrain.Request((i % 9) - 4, (i / 9) - 4);
        }

        s.Wait(() => terrain.Pump() >= 0 && terrain.InFlight == 0); // the only worker is held below
        using var streamer = new ColumnStreamer(s.World, s.Jobs, static (_, _) => true, 2);
        streamer.EnableLight(s.Light);
        streamer.SetFocus([new Double3(8, 10, 8)]);
        s.Held = true;
        for (int pumps = 1; streamer.Light!.SolvingCount < 20; pumps++)
        {
            Assert.True(pumps < 20, "slots are missing");
            streamer.PumpVisits(100_000);
            Assert.True(streamer.Light.Jobs!.Created <= LightJobs.MaxNewSlots * pumps);
        }
    }

    [Test]
    public void StreamerIsInvalidatedAndDisposedWhileColumnsAreSolved()
    {
        using var s = new Stage();
        using var streamer = new ColumnStreamer(s.World, s.Jobs, static (_, _) => true, 2);
        streamer.EnableLight(s.Light);
        streamer.SetFocus([new Double3(8, 10, 8)]);
        s.Held = true;
        s.Wait(() =>
        {
            streamer.PumpVisits(1000);
            return s.Holding;
        });
        s.World.SetColumn(8, 8, [TerrainSpan.Make(-32, 20, s.Rock, default)]);
        streamer.InvalidateColumn(0, 0);
        streamer.Pump(1); // comes back although the workers are held
        Assert.False(streamer.IsSettled);
        s.LetGo();
        s.Wait(() =>
        {
            streamer.PumpVisits(1000);
            return streamer.IsSettled && streamer.TryGetLight(new Int3(8, 19, 8), out _, out _);
        });
        Assert.True(streamer.TryGetLight(new Int3(8, 19, 8), out int sky, out int block) && (sky, block) == (0, 0));

        s.Held = true;
        streamer.InvalidateColumn(0, 0);
        s.Wait(() =>
        {
            streamer.PumpVisits(1000);
            return s.Holding;
        });
        streamer.Dispose();
        s.LetGo();
        s.Wait(() => !s.Holding);
        s.World.Fill(new Int3(8, 25, 8), s.Lamp); // the streamer does not listen any more
        Assert.Equal(0, s.Log.Count);
    }

    [Test]
    public void EditsInTurnInTwoColumnsDoNotKeepThemDark()
    {
        using var s = new Stage();
        using var streamer = new ColumnStreamer(s.World, s.Jobs, static (_, _) => true, 2);
        streamer.EnableLight(s.Light);
        streamer.SetFocus([new Double3(8, 10, 8)]);
        s.Wait(() =>
        {
            streamer.PumpVisits(20_000);
            return streamer.IsSettled && streamer.IsReady(3, 0) && streamer.IsReady(-3, 0);
        });
        streamer.InvalidateColumn(0, 0);
        int edits = 0;
        while (!streamer.TryGetLight(new Int3(8, 25, 8), out _, out _) || !streamer.TryGetLight(new Int3(24, 25, 8), out _, out _))
        {
            Assert.True(edits < 60, "the columns stay dark");
            s.World.Fill(new Int3(8 + (16 * (edits & 1)), 12 + (edits >> 1 & 7), 8), (edits & 16) == 0 ? s.Lamp : s.Rock);
            edits++;
            streamer.PumpVisits(100_000);
            s.Wait(() => streamer.Light!.Jobs!.Unfinished == 0); // the workers are done in every tick
        }

        s.Wait(() =>
        {
            streamer.PumpVisits(20_000);
            return streamer.IsSettled;
        });
        s.Compare(streamer);
    }

    [Test]
    public void LampRemovedInFlightLeavesNoLightWhenItsColumnIsDropped()
    {
        for (int visits = 1; visits < 6000; visits += 150)
        {
            using var s = new Stage();
            using var streamer = new ColumnStreamer(s.World, s.Jobs, static (_, _) => true, 2);
            var lamp = new Int3(40, 12, 8); // column 2 of the first place
            s.World.Fill(lamp, s.Lamp);
            streamer.EnableLight(s.Light);
            streamer.SetFocus([new Double3(8, 10, 8)]);
            s.Wait(() =>
            {
                streamer.PumpVisits(20_000);
                return streamer.IsSettled && streamer.IsReady(3, 0) && streamer.IsReady(-3, 0);
            });
            streamer.InvalidateColumn(2, 0);
            s.Held = true;
            s.Wait(() =>
            {
                streamer.PumpVisits(1);
                return s.Holding;
            });
            s.World.Excavate(lamp);
            streamer.PumpVisits(1000);
            s.LetGo();
            s.Wait(() => streamer.Light!.Jobs!.Unfinished == 0);
            streamer.PumpVisits(visits); // perhaps in the middle of taking the light of the lamp away
            streamer.SetFocus([new Double3(-56, 10, 8)]);
            streamer.PumpVisits(1);
            streamer.SetFocus([new Double3(8, 10, 8)]);
            s.Wait(() =>
            {
                streamer.PumpVisits(20_000);
                return streamer.IsSettled && streamer.TryGetLight(lamp, out _, out _) && streamer.IsReady(3, 0);
            });
            for (int x = 20; x < 48; x++)
            {
                Assert.True(streamer.TryGetLight(new Int3(x, 12, 8), out _, out int block));
                Assert.Equal(0, block, $"at {x} after {visits}");
            }
        }
    }

    /// <summary>Four columns around the origin with a lamp at every border, and one worker.</summary>
    private sealed class Stage : IDisposable, ILogSink
    {
        private static readonly WorldLayout Layout = new(-32, 32);

        private readonly ManualResetEventSlim _gate = new(true);
        private readonly int _mainThread = Environment.CurrentManagedThreadId;
        private volatile bool _held;
        private volatile bool _holding;
        private int _callsOnWorkers;

        public Stage()
        {
            var materials = new MaterialRegistry();
            Rock = materials.RegisterMaterial("t:rock", MaterialFlags.Solid | MaterialFlags.Opaque);
            Lamp = materials.RegisterMaterial("t:lamp", MaterialFlags.Solid);
            Jobs = new JobScheduler(1);
            World = new VoxelWorld(Layout, materials, new Ground(Rock, Lamp));
            TerrainCache terrain = World.EnableTerrainCache(Jobs, 256);
            for (int i = 0; i < 4; i++)
            {
                terrain.Request((i & 1) - 1, (i >> 1) - 1);
            }

            Wait(() => terrain.Pump() >= 0 && terrain.InFlight == 0);
            Field = new VoxelLightField(World, Layout, Light, new LightSettings(), Jobs, new Logger(this, "test"));
            World.CellEdited += Field.OnCellChanged;
        }

        public MaterialId Rock { get; }

        public MaterialId Lamp { get; }

        public JobScheduler Jobs { get; }

        public VoxelWorld World { get; }

        public VoxelLightField Field { get; }

        public ConcurrentQueue<string> Log { get; } = new();

        public bool FailOnWorkers { get; set; }

        public int CallsOnWorkers => Volatile.Read(ref _callsOnWorkers);

        /// <summary>A worker waits in the light delegate.</summary>
        public bool Holding => _holding;

        public bool Held
        {
            set
            {
                _gate.Reset();
                _held = value;
            }
        }

        public void Write(LogLevel level, string category, string message, Exception? error) => Log.Enqueue(message);

        public LightProps Light(in CellInfo cell)
        {
            if (Environment.CurrentManagedThreadId == _mainThread)
            {
                return Props(in cell);
            }

            Interlocked.Increment(ref _callsOnWorkers);
            if (FailOnWorkers)
            {
                throw new InvalidOperationException("test");
            }

            if (_held)
            {
                _holding = true;
                _gate.Wait();
                _holding = false;
            }

            return Props(in cell);
        }

        public void Request()
        {
            for (int i = 0; i < 4; i++)
            {
                Field.RequestColumn((i & 1) - 1, (i >> 1) - 1);
            }
        }

        /// <summary>Requests the columns and waits until a worker is in the middle of the first.</summary>
        public void Hold()
        {
            Held = true;
            Request();
            Field.Process(1000);
            Wait(() => Holding);
        }

        public void LetGo()
        {
            _held = false;
            _gate.Set();
        }

        public void Finish() => Wait(() =>
        {
            Field.Process(20_000);
            return Field.IsSettled;
        });

        public void Wait(Func<bool> done)
        {
            long start = Stopwatch.GetTimestamp();
            while (!done())
            {
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 30, "it hangs");
                Thread.Yield();
            }
        }

        /// <summary>The light of a streamer around the origin equals what the old solver makes of it.</summary>
        public void Compare(ColumnStreamer streamer)
        {
            var reference = new ReferenceLightField(World, Layout, Props, new LightSettings());
            for (int i = 0; i < 81; i++)
            {
                reference.RequestColumn((i % 9) - 4, (i / 9) - 4);
            }

            while (reference.Process(1 << 20) > 0)
            {
            }

            for (int i = 0; i < 64 * 64 * Layout.Height; i++)
            {
                var cell = new Int3((i & 63) - 32, (i >> 12) + Layout.MinY, ((i >> 6) & 63) - 32);
                Assert.True(streamer.TryGetLight(cell, out int sky, out int block), "not lit");
                Assert.True(reference.LightAt(cell) == (sky | (block << 4)), $"light at {cell}");
            }
        }

        public void Compare()
        {
            Assert.Equal((0, 4), (Field.OverflowCount, Field.ColumnCount));
            var reference = new ReferenceLightField(World, Layout, Props, new LightSettings());
            for (int i = 0; i < 4; i++)
            {
                Assert.True(Field.IsColumnLit((i & 1) - 1, (i >> 1) - 1));
                reference.RequestColumn((i & 1) - 1, (i >> 1) - 1);
            }

            while (reference.Process(1 << 20) > 0)
            {
            }

            for (int i = 0; i < 1024 * Layout.Height; i++)
            {
                var cell = new Int3((i & 31) - 16, (i >> 10) + Layout.MinY, ((i >> 5) & 31) - 16);
                Assert.True(reference.LightAt(cell) == Field.LightAt(cell), $"{Field.LightAt(cell):x2} at {cell}");
            }
        }

        public void Dispose()
        {
            LetGo();
            Jobs.Dispose();
            _gate.Dispose();
        }

        private LightProps Props(in CellInfo cell) =>
            cell.Material == Rock ? new LightProps(0, 15) : cell.Material == Lamp ? new LightProps(14, 0) : default;
    }

    private sealed class Ground(MaterialId rock, MaterialId lamp) : IBaseField
    {
        public GeneratorKey Key => new("test:light-jobs", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            sample.Surface = Fixed.FromCells(8);
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
            (x, y, z) is (-1, 4, -8) or (0, 3, 8) or (8, 2, -1) or (-8, 5, 0) ? lamp : y >= 8 || y is >= 2 and < 6 ? default : rock;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }
}
