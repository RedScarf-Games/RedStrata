using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

public sealed class WorldViewTests
{
    [Test]
    public void EverythingInTheRadiusIsBuilt()
    {
        foreach (bool terrain in new[] { true, false })
        {
            using var s = new ViewStage(terrain);
            s.Open(s.Looks);
            Assert.False(s.View.IsComplete);
            s.Complete();
            Assert.Equal(25 * 4, s.View.ResidentCount);
            Assert.Equal(25 * 4, s.Sink.Shown.Count);
            Assert.Equal((0, 0), (s.View.InFlight, s.View.QueueLength));
            s.CheckMeshes(s.Looks);
            s.CheckLight();
            if (terrain)
            {
                Assert.True(s.Voxels.Terrain!.IsAreaReady(3, -3), "terrain reaches one chunk further than light");
            }

            Assert.True(s.Log.Lines.IsEmpty);
        }
    }

    [Test]
    public void LostMeshesAreBuiltAgainWithTheSameLight()
    {
        using var s = new ViewStage();
        int lit = 0;
        s.Open(new BlockLooks(s.Looks.Appearance, (in CellInfo c) =>
        {
            Interlocked.Increment(ref lit);
            return s.Looks.Light!(in c);
        }));
        s.Complete();
        s.Eye = new Double3(24, 10, 8); // leaves shown columns beyond the radius
        s.Complete();
        int before = lit;
        s.Sink.Lose();
        s.Step(s.Eye);
        Assert.False(s.View.IsComplete);
        s.Complete();
        Assert.Equal(25 * 4, s.View.ResidentCount);
        Assert.Equal(25 * 4, s.Sink.Shown.Count);
        s.CheckMeshes(s.Looks);
        Assert.Equal(before, lit, "the light is not solved again");

        // With jobs under way and sections waiting. Every one is shown once.
        using var gate = new ManualResetEventSlim();
        s.Builder.BuildAll = true;
        s.Builder.Building = _ => gate.Wait();
        s.Sink.Lose();
        s.Until(() => s.View is { InFlight: > 0, QueueLength: > 0 }, "busy");
        s.Sink.Lose();
        s.Idle();
        gate.Set();
        s.Complete();
        Assert.Equal((0, 0), (s.View.InFlight, s.View.QueueLength));
        Assert.Equal(25 * 4, s.View.ResidentCount);
        Assert.True(s.Sink.Sets.Count == 25 * 4 && s.Sink.Sets.Values.All(n => n == 1), "shown once");
        s.CheckMeshes(s.Looks);

        // Moving away removes only what is shown; the sink checks that.
        s.Sink.Lose();
        s.Eye = new Double3(2000, 10, 8);
        s.Complete();
        Assert.Equal(25 * 4, s.Sink.Shown.Count);
        Assert.True(s.Log.Lines.IsEmpty);
    }

    [Test]
    public void NothingIsBuiltBeforeItsNeighboursAreReady()
    {
        using var s = new ViewStage();
        bool open = false;
        var gathered = new HashSet<SectionPos>();
        s.Ready = (x, z) => open || (x, z) != (1, 1);
        s.Open(s.Looks);
        s.Builder.Gathering = at => gathered.Add(at);
        s.Until(() => s.View.ResidentCount == (25 - 9) * 4 && s.View.InFlight == 0, "built around the gap");
        s.Idle();
        Assert.False(s.View.IsComplete);
        Assert.False(gathered.Any(at => Math.Abs(at.Cx - 1) <= 1 && Math.Abs(at.Cz - 1) <= 1));
        Assert.False(s.View.Light!.IsColumnLit(1, 1), "no light from unloaded cells");
        open = true;
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
    }

    [Test]
    public void NothingIsBuiltBeforeTheTerrainIsThere()
    {
        using var s = new ViewStage();
        using var gate = new ManualResetEventSlim();
        s.Field.Sampling = (x, z) =>
        {
            if (x >> 4 == -1 && z >> 4 == 0)
            {
                gate.Wait();
            }
        };
        s.Open(s.Dark);
        s.Until(() => s.View.ResidentCount == (25 - 9) * 4 && s.View.InFlight == 0, "built around the gap");
        s.Idle();
        Assert.Equal((25 - 9) * 4, s.View.ResidentCount);
        gate.Set();
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void FailedTerrainIsRequestedAgain()
    {
        using var s = new ViewStage();
        int failures = 1;
        s.Field.Sampling = (x, z) =>
        {
            if (x >> 4 == 1 && z >> 4 == 0 && Interlocked.Decrement(ref failures) >= 0)
            {
                throw new InvalidOperationException("test");
            }
        };
        s.Open(s.Dark);
        s.Complete();
        Assert.Equal(1, s.Voxels.Terrain!.Failures);
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void EditRebuildsWhatTouchesTheCell()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        foreach ((Int3 cell, int sections) in new[]
        {
            (new Int3(15, 15, 15), 8), (new Int3(-16, 0, -16), 8), (new Int3(8, 8, 8), 1), (new Int3(0, 8, 8), 2), (new Int3(16, 8, 31), 4),
            (new Int3(8, -32, 8), 1), (new Int3(8, 31, 16), 2),
        })
        {
            s.Sink.Sets.Clear();
            s.Voxels.Fill(cell, s.Glass);
            Assert.False(s.View.IsComplete);
            s.Complete();
            Assert.Equal(sections, s.Sink.Sets.Count, cell.ToString());
            foreach ((SectionPos at, int count) in s.Sink.Sets)
            {
                Assert.Equal(1, count);
                Assert.True(Touches(at.Cx, cell.X) && Touches(at.Sy, cell.Y) && Touches(at.Cz, cell.Z), $"{at} for {cell}");
            }

            s.CheckMeshes(s.Dark);
        }

        static bool Touches(int section, int cell) => cell >= (section * 16) - 1 && cell <= (section * 16) + 16;
    }

    [Test]
    public void EditDuringAJobIsShownAfterTheOneBefore()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        using var gate = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        s.Builder.Building = _ =>
        {
            entered.Set();
            gate.Wait();
        };
        s.Sink.Sets.Clear();
        var at = new SectionPos(0, 1, 0);
        s.Voxels.Fill(new Int3(8, 24, 8), s.Rock);
        s.Until(() => entered.IsSet, "building");
        byte[] old = s.Sink.Shown[at].Opaque;
        s.Voxels.Fill(new Int3(8, 26, 8), s.Rock);
        s.Idle();
        Assert.Equal((1, 0), (s.View.InFlight, s.Sink.Sets.Count));
        gate.Set();
        s.Complete();
        Assert.Equal(2, s.Sink.Sets[at], "both results");
        Assert.False(s.Sink.Shown[at].Opaque.AsSpan().SequenceEqual(old));
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void NothingWaitsForeverWithoutTime()
    {
        // One section always fails, and the nearest column changes before every update.
        var bad = new SectionPos(0, -1, 0);
        foreach (bool frame in new[] { false, true })
        {
            using var s = new ViewStage();
            s.Options = frame ? s.Options with { FrameMs = 0 } : s.Options with { GatherMs = 0 };
            s.Open(s.Dark);
            s.Builder.BuildAll = true;
            s.Builder.Building = at =>
            {
                if (at == bad)
                {
                    throw new InvalidOperationException("bad");
                }
            };
            int edits = 0;
            var shown = new HashSet<byte[]>();
            s.Until(() =>
            {
                s.Time.Seconds += 60;
                s.Voxels.Fill(new Int3(8, 8 + (edits % 8), 8), edits / 8 % 2 == 0 ? s.Rock : s.Glass);
                edits++;
                if (s.Sink.Shown.TryGetValue(new SectionPos(0, 0, 0), out (byte[] Opaque, byte[] Translucent, byte[] Surface) mesh))
                {
                    shown.Add(mesh.Opaque);
                }

                return s.View.ResidentCount == 99 && shown.Count > 5;
            }, "all but one, and the edited one keeps changing");
            Assert.False(s.View.IsComplete);
            s.Builder.Building = null;
            s.View.InvalidateAll();
            s.Complete();
            s.CheckMeshes(s.Dark);
        }
    }

    [Test]
    public void SlowFramesGetMoreJobsAndSlowWorkersFewer()
    {
        using var s = new ViewStage(workers: 1);
        s.Open(s.Dark);
        s.Builder.BuildAll = true;
        s.Complete();
        const int least = 4; // for one worker

        // Between two updates of a slow game the worker finishes everything it got.
        s.View.InvalidateAll();
        int started = 0, finished = 0, updates = 0, most = 0;
        s.Builder.Gathering = _ => started++;
        s.Builder.Building = _ => Interlocked.Increment(ref finished);
        s.Until(() =>
        {
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref finished) == started, 10_000));
            Thread.Sleep(2); // the last job still has to end
            updates++;
            most = Math.Max(most, s.View.MaxInFlight);
            return s.View.IsComplete;
        });
        Assert.True(most >= 4 * least, $"{most} jobs at a time, {least} before");
        Assert.True(updates < 100 / least, $"{updates} updates for 100 sections");
        s.CheckMeshes(s.Dark);

        // Jobs that wait for a long time are only outdated sooner.
        using var gate = new ManualResetEventSlim();
        s.Builder.Building = _ => gate.Wait();
        s.View.InvalidateAll();
        s.Until(() => s.View.InFlight >= s.View.MaxInFlight, "every slot in use");
        s.Idle(80);
        Assert.InRange(s.View.MaxInFlight, least, most - 1);

        // The queue waits. Nothing asks about its columns again and again.
        int asked = 0;
        s.Ready = (_, _) => ++asked > 0;
        s.Idle();
        Assert.True(s.View.QueueLength > 0);
        Assert.Equal(0, asked);
        gate.Set();
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void ExceptionInAnUpdateLeavesNoOldCopies()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        bool thrown = false;
        s.Sink.Setting = () =>
        {
            if (!thrown)
            {
                thrown = true;
                throw new InvalidOperationException("sink");
            }
        };
        s.View.InvalidateAll();
        Assert.Throws<InvalidOperationException>(() => s.Complete());
        for (int x = -16; x < 32; x++)
        {
            s.Voxels.Fill(new Int3(x, 14, 8), s.Rock);
        }

        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void MovingAwayReleasesSectionsTerrainAndLight()
    {
        using var s = new ViewStage();
        s.Open(s.Looks);
        s.Complete();

        // One chunk further everything old is still kept.
        s.Eye = new Double3(24, 10, 8);
        s.Complete();
        Assert.Equal(30 * 4, s.View.ResidentCount);
        s.CheckMeshes(s.Looks);

        s.Eye = new Double3(1000, 10, -2000);
        s.Complete();
        Assert.Equal(25 * 4, s.View.ResidentCount);
        Assert.Equal(25 * 4, s.Sink.Shown.Count);
        Assert.Equal(49, s.View.Light!.ColumnCount);
        s.Until(() => s.Voxels.Terrain!.InFlight == 0 && s.Voxels.Terrain.PendingCancelled == 0, "drained");
        Assert.InRange(s.Voxels.Terrain!.ReadyCount, 49, 81);
        Assert.False(s.Voxels.Terrain.IsReady(0, 0));
        s.CheckMeshes(s.Looks);

        s.Eye = new Double3(8, 10, 8);
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
    }

    [Test]
    public void ReturningBeforeTheOldPlaceIsDropped()
    {
        using var s = new ViewStage();
        s.Options = s.Options with { GatherMs = 10_000 };
        s.Open(s.Dark);
        s.Builder.BuildAll = true;
        s.View.LeaveMs = s.Streamer.LeaveMs = 0; // one column per update
        s.Complete();
        using var gate = new ManualResetEventSlim(true);
        s.Builder.Building = _ => gate.Wait();
        foreach (bool byRadius in new[] { false, true })
        {
            gate.Reset();
            s.View.InvalidateAll();
            s.Step(s.Eye);
            Assert.True(s.View.QueueLength >= 100 - 64, "at most 64 jobs run, however slow the frames before were");
            if (byRadius)
            {
                s.Streamer.Radius = 4;
                s.Step(s.Eye);
                s.Streamer.Radius = 2;
                s.Step(s.Eye);
            }

            s.Step(new Double3(5000, 10, 8));
            Assert.True(s.View.ResidentCount > 80, "most is still there");
            gate.Set();
            s.Complete();
            s.CheckMeshes(s.Dark);
        }
    }

    [Test]
    public void FewColumnsWaitForLightWhileMoving()
    {
        using var s = new ViewStage();
        s.Options = s.Options with { LightMs = 0 };
        s.Radius = 6;
        s.Open(s.Looks);
        for (int i = 0; i < 60; i++)
        {
            s.Step(s.Eye + new Double3(16 * i, 0, 0));
            int waiting = s.View.Light!.ColumnCount;
            for (int z = -10; z <= 10; z++)
            {
                for (int x = -10; x <= 80; x++)
                {
                    waiting -= s.View.Light.IsColumnLit(x, z) ? 1 : 0;
                }
            }

            Assert.InRange(waiting, 0, 32);
            Thread.Sleep(1);
        }
    }

    [Test]
    public void MovingWhileLoadingLeavesNothingBehind()
    {
        using var s = new ViewStage();
        s.Open(s.Looks);
        var random = new Random(5);
        for (int i = 0; i < 400; i++)
        {
            s.Eye += new Double3(random.Next(-3, 10), 0, random.Next(-9, 5));
            s.Step(s.Eye);
            if (i % 40 == 0)
            {
                s.Eye += new Double3(random.Next(-200, 200), 0, 100);
            }
        }

        s.Complete();
        s.CheckMeshes(s.Looks);
        foreach (SectionPos at in s.Sink.Shown.Keys)
        {
            Assert.True(Math.Abs(at.Cx - Math.Floor(s.Eye.X / 16)) <= 3 && Math.Abs(at.Cz - Math.Floor(s.Eye.Z / 16)) <= 3);
        }

        Assert.Equal(s.Sink.Shown.Count, s.View.ResidentCount);
        Assert.True(s.View.Light!.ColumnCount <= 81);
    }

    [Test]
    public void RulesAndViewShareTheLight()
    {
        using var s = new ViewStage();
        s.Streamer.EnableLight(s.Looks.Light!);
        VoxelLightField light = s.Streamer.Light!;
        s.Streamer.SetFocus([s.Eye]);
        long start = Stopwatch.GetTimestamp();
        while (!s.Streamer.IsReady(3, 3))
        {
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, "not lit");
            s.Streamer.PumpVisits(100_000);
        }

        s.Open(s.Lamps); // the light that is on already counts
        Assert.True(ReferenceEquals(light, s.View.Light));
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
        Assert.Throws<InvalidOperationException>(() => new WorldView(new FakeSink(), s.Streamer, s.Looks, s.Options));

        // Rules may finish the light before the view looks.
        s.Voxels.Excavate(new Int3(9, 5, 9));
        s.Voxels.Excavate(new Int3(9, 4, 9));
        Assert.False(s.View.IsComplete);
        byte before = light.LightAt(new Int3(9, 4, 9));
        for (int i = 0; i < ColumnStreamer.MaxStepsWithoutPump; i++)
        {
            s.Streamer.PumpVisits(1_000_000); // leaves it to the view
        }

        Assert.Equal(before, light.LightAt(new Int3(9, 4, 9)));
        s.Streamer.PumpVisits(1_000_000);
        Assert.NotEqual(before, light.LightAt(new Int3(9, 4, 9)));
        Assert.False(s.View.IsComplete);
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.View.Dispose();
        s.Voxels.Fill(new Int3(9, 5, 9), s.Rock);
        s.Streamer.PumpVisits(1_000_000);
        Assert.Equal((49, true), (light.ColumnCount, light.IsColumnLit(0, 0)));
        s.CheckLight();
    }

    [Test]
    public void WithoutLightNothingIsKeptAfterTheView()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        s.View.Dispose();
        Assert.Equal((0, 0), (s.Voxels.Terrain!.ReadyCount + s.Voxels.Terrain.InFlight, s.Streamer.ColumnCount));
        s.Open(s.Dark);
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void ViewCentresOnTheFocusNearestToTheEye()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.View.Update(s.Eye);
        Assert.Equal(0, s.Streamer.ColumnCount, "no focus yet");
        s.Streamer.SetFocus([new Double3(500, 10, 8), new Double3(8, 10, 8)]);
        long start = Stopwatch.GetTimestamp();
        while (!s.View.IsComplete)
        {
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, "not complete");
            s.View.Update(new Double3(40, 10, 8)); // two chunks beside the focus
            Thread.Yield();
        }

        s.CheckMeshes(s.Dark);
        Assert.Equal(25 * 4, s.View.ResidentCount);
        s.View.Update(new Double3(400, 10, 8));
        Assert.False(s.View.IsComplete);
        s.Streamer.SetFocus(default);
        s.View.Update(s.Eye);
        Assert.False(s.View.IsComplete);
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void FailingSectionDoesNotStopTheOthers()
    {
        foreach (bool worker in new[] { true, false })
        {
            using var s = new ViewStage();
            s.Open(s.Dark);
            var bad = new SectionPos(1, 0, -1);
            int attempts = 0;
            bool broken = true;
            void Throw(SectionPos at)
            {
                if (at == bad)
                {
                    Interlocked.Increment(ref attempts);
                    if (Volatile.Read(ref broken))
                    {
                        throw new InvalidOperationException("test");
                    }
                }
            }

            if (worker)
            {
                s.Builder.Building = Throw;
            }
            else
            {
                s.Builder.Gathering = Throw;
            }

            for (int i = 1; i <= 3; i++)
            {
                s.Until(() => s.View.ResidentCount == 99 && s.View.InFlight == 0 && s.Log.Lines.Count == i, $"failed {i} times");
                s.Idle();
                Assert.Equal((i, i), (Volatile.Read(ref attempts), s.Log.Lines.Count), "not before a second has passed");
                s.Time.Seconds += 1;
            }

            s.Time.Seconds += 1000;
            s.Idle();
            Assert.Equal((3, false), (Volatile.Read(ref attempts), s.View.IsComplete), "waits for an edit");
            Assert.True(s.Log.Lines.All(l => l.Level == LogLevel.Error));
            Volatile.Write(ref broken, false);
            s.Voxels.Fill(new Int3(24, 8, -8), s.Rock);
            s.Complete();
            Assert.Equal(4, Volatile.Read(ref attempts));
            s.CheckMeshes(s.Dark);
        }
    }

    [Test]
    public void DisposeWithRunningJobsThenASecondView()
    {
        using var s = new ViewStage(workers: 2);
        WorldView first = s.Open(s.Looks);
        FakeSink firstSink = s.Sink;
        s.Complete(); // the workers that are held below are needed for terrain and light
        using var gate = new ManualResetEventSlim();
        s.Builder.Building = _ => gate.Wait();
        for (int i = 0; i < 25; i++)
        {
            s.Voxels.Fill(new Int3((((i % 5) - 2) * 16) + 8, 13, (((i / 5) - 2) * 16) + 8), s.Glass);
        }

        s.Until(() => first.InFlight == first.MaxInFlight, "every slot in use");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(100);
            gate.Set();
        });
        long start = Stopwatch.GetTimestamp();
        first.Dispose();
        first.Dispose();
        Assert.InRange(Stopwatch.GetElapsedTime(start).TotalSeconds, 0.05, 1.9);
        Assert.True(firstSink.Disposed);
        Assert.Equal((0, 0, 0, false), (first.ResidentCount, first.InFlight, first.QueueLength, first.IsComplete));
        Assert.True(ReferenceEquals(first.Light, s.Streamer.Light), "the light goes on without the view");
        Assert.Throws<ObjectDisposedException>(() => first.Update(default));

        s.Open(s.Looks);
        s.Voxels.Fill(new Int3(8, 20, 8), s.Rock); // the first view does not hear of it
        first.Invalidate(default);
        first.InvalidateAll();
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
    }

    [Test(Category = "slow")]
    public void DisposeDoesNotWaitForeverForAStuckJob()
    {
        using var s = new ViewStage(workers: 2);
        s.Open(s.Dark);
        using var gate = new ManualResetEventSlim();
        int stuck = 0;
        s.Builder.Building = _ =>
        {
            Interlocked.Increment(ref stuck);
            gate.Wait();
        };

        // Not every slot: stuck workers make no more terrain, so there may be too few sections to fill them.
        s.Until(() => Volatile.Read(ref stuck) == s.Jobs.WorkerCount, "every worker stuck");
        long start = Stopwatch.GetTimestamp();
        s.View.Dispose();
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        gate.Set();
        Assert.InRange(seconds, 1.9, 10);
    }

    [Test]
    public void CompleteViewAllocatesNothing()
    {
        using var s = new ViewStage();
        s.Open(s.Looks);
        s.Complete();
        using (NoGcScope.Enter())
        {
            Update(200);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Update(2000);
            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        void Update(int count)
        {
            for (int i = 0; i < count; i++)
            {
                s.Step(s.Eye + new Double3(i % 5, i % 3, 0));
            }

            Assert.True(s.View.IsComplete);
        }
    }

    [Test]
    public void WaitingViewAllocatesNothing()
    {
        using var s = new ViewStage();
        s.Ready = (x, z) => (x, z) != (1, 1);
        s.Open(s.Looks);
        s.Until(() => s.View.ResidentCount == (25 - 9) * 4 && s.View.InFlight == 0, "built around the gap");
        s.Idle();
        using (NoGcScope.Enter())
        {
            s.Step(s.Eye);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; i++)
            {
                s.Step(s.Eye);
            }

            Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    [Test]
    public void ColumnAndObjectEditsUpdateLightAndMeshes()
    {
        using var s = new ViewStage();
        s.Open(s.Looks);
        s.Complete();

        // A shaft at the corner of the column and a roof: both change light and shading in the neighbours.
        TerrainSpan[] shaft = [TerrainSpan.Make(-32, -30, s.Rock, default)];
        s.Voxels.SetColumn(15, 15, shaft);
        s.Voxels.SetColumn(0, 0, [TerrainSpan.Make(-32, 6, s.Rock, default), TerrainSpan.Make(20, 22, s.Rock, default)]);
        Assert.False(s.View.IsComplete);
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();

        // Everything in the column and around it, for changes that nobody reports.
        s.Sink.Sets.Clear();
        s.Streamer.InvalidateColumn(0, 0);
        Assert.False(s.View.IsComplete);
        s.Complete();
        for (int z = -1; z <= 1; z++)
        {
            for (int x = -1; x <= 1; x++)
            {
                for (int y = -2; y < 2; y++)
                {
                    Assert.True(s.Sink.Sets.ContainsKey(new SectionPos(x, y, z)), $"{x}, {y}, {z}");
                }
            }
        }

        s.CheckMeshes(s.Looks);
        s.CheckLight();
        s.Voxels.RevertColumn(15, 15);
        s.Voxels.RevertColumn(0, 0);
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
        s.Streamer.InvalidateColumn(5000, 5000);
        s.Complete();
        s.View.Dispose();

        // A game may draw objects as part of the terrain.
        var looks = new BlockLooks((in CellInfo c) => c.ObjectId != 0 ? new VoxelAppearance(VoxelRenderMode.Opaque, 1, 1, 1) : s.Looks.Appearance(in c));
        s.Open(looks);
        s.Complete();
        var at = new Int3(8, 20, 8);
        Assert.True(s.Voxels.AddObject(at, 7));
        s.Complete();
        Assert.True(s.Sink.Shown[new SectionPos(0, 1, 0)].Opaque.Length > 0);
        Assert.True(s.Voxels.RemoveObject(at, 7));
        s.Complete();
        Assert.Equal(0, s.Sink.Shown[new SectionPos(0, 1, 0)].Opaque.Length);
    }

    [Test]
    public void EditsOfManyCellsUpdateLightAndMeshes()
    {
        using var s = new ViewStage();
        s.Open(s.Dark);
        s.Complete();
        s.Sink.Sets.Clear();
        s.Voxels.SetColumn(15, 8, [TerrainSpan.Make(-32, 1, s.Rock, default), TerrainSpan.Make(15, 16, s.Rock, default)]);
        s.Complete();
        Assert.True(s.Sink.Sets.Keys.ToHashSet().SetEquals([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0)]), string.Join("; ", s.Sink.Sets.Keys));
        s.CheckMeshes(s.Dark);
        s.View.Dispose();

        // While light is solved and meshes are built, more cells in a chunk than one solve remembers.
        s.Open(s.Lamps);
        var random = new Random(5);
        TerrainSpan[] spans = new TerrainSpan[2];
        for (int step = 0; step < 60; step++)
        {
            for (int i = 0; i < step % 12; i++)
            {
                int x = random.Next(-18, 18), z = random.Next(-18, 18);
                if (random.Next(4) == 0)
                {
                    s.Voxels.RevertColumn(x, z);
                }
                else
                {
                    spans[0] = TerrainSpan.Make(-32, random.Next(-31, 10), s.Rock, default);
                    spans[1] = TerrainSpan.Make(20, random.Next(21, 32), random.Next(2) == 0 ? s.Glass : s.Rock, default);
                    s.Voxels.SetColumn(x, z, spans);
                }
            }

            s.Step(s.Eye);
        }

        s.Complete();
        s.CheckMeshes(s.Lamps);
        s.CheckLight(s.Lamps);
    }

    [Test]
    public void SteppedLandIsLitAndRebuilt()
    {
        using var s = new ViewStage(stepped: true);
        s.Open(s.Looks);
        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
        Assert.True(s.Sink.Shown.Values.Count(m => m.Surface.Length > 0) > 20);

        // The sky reaches all of the open land, so there are no dark seams between the steps.
        foreach ((SectionPos at, (byte[] Opaque, byte[] Translucent, byte[] Surface) mesh) in s.Sink.Shown)
        {
            foreach (SurfaceVertex v in MemoryMarshal.Cast<byte, SurfaceVertex>(mesh.Surface))
            {
                Assert.True(at.Sy < 0 || v.Light == 15, $"light {v.Light:x2} at {v.X}, {v.Y}, {v.Z} in {at}");
            }
        }

        // Only the height within a cell changes.
        s.Voxels.SetSurface(8, 8, new Fixed((12 * 256) + 100), s.Loam);
        s.Complete();
        byte[] before = s.Sink.Shown[new SectionPos(0, 0, 0)].Surface;
        s.Voxels.SetSurface(8, 8, new Fixed((12 * 256) + 101), s.Loam);
        s.Complete();
        Assert.False(before.AsSpan().SequenceEqual(s.Sink.Shown[new SectionPos(0, 0, 0)].Surface));
        s.CheckMeshes(s.Looks);

        var random = new Random(7);
        for (int step = 0; step < 60; step++)
        {
            for (int i = 0; i < step % 9; i++)
            {
                int x = random.Next(-18, 18), z = random.Next(-18, 18);
                switch (random.Next(6))
                {
                    case 0: s.Voxels.RevertColumn(x, z); break;
                    case 1: s.Voxels.AddObject(new Int3(x, random.Next(4, 10), z), (step * 10) + i + 1); break;
                    case 2: s.Voxels.Fill(new Int3(x, random.Next(4, 12), z), s.Rock); break;
                    default: s.Voxels.SetSurface(x, z, new Fixed(random.Next(-4 * 256, 14 * 256)), s.Loam); break;
                }
            }

            s.Step(s.Eye);
        }

        s.Complete();
        s.CheckMeshes(s.Looks);
        s.CheckLight();
    }

    [Test]
    public void LandPutOnAStepClosesItsGap()
    {
        // The write changes two cells: the new one, and the step below it that becomes full.
        using var s = new ViewStage(stepped: true);
        for (int i = 0; i < 18 * 18; i++)
        {
            s.Voxels.SetColumn((i % 18) - 1, (i / 18) - 1, [TerrainSpan.Make(-32, 15, s.Rock, default), TerrainSpan.Make(20, 21, s.Rock, default)]);
        }

        s.Open(s.Lamps);
        foreach (int y in new[] { 15, 16 })
        {
            s.Voxels.SetSurface(8, 8, new Fixed((y * 256) + 128), s.Loam);
            s.Voxels.Fill(new Int3(9, y, 8), s.Glass); // a lamp
            s.Complete();
            s.CheckLight(s.Lamps);
            s.Voxels.Fill(new Int3(8, y + 1, 8), s.Rock);
            s.Complete();
            s.CheckLight(s.Lamps);
            s.CheckMeshes(s.Lamps);
            s.Voxels.RevertColumn(9, 8);
        }
    }

    [Test]
    public void GameCanDrawTheSurfaceItself()
    {
        using var s = new ViewStage(stepped: true);
        int made = 0;
        WorldViewOptions options = s.Options with
        {
            SurfaceMesher = () =>
            {
                Interlocked.Increment(ref made);
                return new OneQuad();
            },
        };
        var sink = new FakeSink();
        s.Streamer.SetFocus([s.Eye]);
        using (var view = new WorldView(sink, s.Streamer, s.Dark, options))
        {
            Complete(view, () => view.IsComplete);
            Assert.True(Volatile.Read(ref made) > 0);
            Assert.True(sink.Shown.Values.All(m => m.Surface.Length is 0 or 64) && sink.Shown.Values.Any(m => m.Surface.Length == 64));
        }

        // A factory without a result is a mistake of the game: it is logged, and the view goes on.
        sink = new FakeSink();
        using (var view = new WorldView(sink, s.Streamer, s.Dark, options with { SurfaceMesher = () => null! }))
        {
            Complete(view, () => !s.Log.Lines.IsEmpty && view.InFlight == 0);
            Assert.False(view.IsComplete);
            Assert.True(s.Log.Lines.All(l => l.Level == LogLevel.Error));
        }

        void Complete(WorldView view, Func<bool> done)
        {
            long start = Stopwatch.GetTimestamp();
            do
            {
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 30, "not complete");
                s.Streamer.SetFocus([s.Eye]);
                view.Update(s.Eye);
                Thread.Yield();
            }
            while (!done());
        }
    }

    private sealed class OneQuad : ISurfaceMesher
    {
        public void Build(in SurfaceInput input, SurfaceMesh output)
        {
            output.Clear();
            output.Quad(default, default, default, default);
        }
    }

    [Test]
    public void ColumnEditedAfterTheStreamerDroppedIt()
    {
        using var s = new ViewStage();
        s.Voxels.SetColumn(24, 8, [TerrainSpan.Make(-32, 20, s.Rock, default)]);
        s.Open(s.Dark);
        s.Complete();
        s.View.LeaveMs = 0;
        s.Streamer.LeaveMs = 1000;
        s.Step(new Double3(5000, 10, 8));
        Assert.True(s.View.ResidentCount > 0);
        s.Voxels.SetColumn(8, 8, [TerrainSpan.Make(-32, 20, s.Rock, default)]);
        s.Voxels.UnloadChunk(new ChunkPos(1, 0)); // nobody reports this one
        s.Streamer.InvalidateColumn(1, 0);
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test]
    public void EachSectionIsBuiltOnceWhileTheWorldLoads()
    {
        using var s = new ViewStage();
        s.Open(s.Lamps);
        var builds = new Dictionary<SectionPos, int>();
        s.Builder.Gathering = section => builds[section] = builds.GetValueOrDefault(section) + 1;
        for (int step = 0; step < 48; step++)
        {
            s.Eye += new Double3(4, 0, 1); // sometimes into the next chunk before the last ones are there
            for (int i = 0; i < step % 5; i++)
            {
                s.Step(s.Eye);
                Thread.Sleep(1);
            }
        }

        s.Complete();
        s.CheckMeshes(s.Lamps);
        Assert.True(builds.Count > 200, $"{builds.Count} sections");
        foreach ((SectionPos section, int count) in builds)
        {
            Assert.Equal(1, count, section.ToString());
        }
    }

    [Test]
    public void EditBuildsOnlyWhatItTouches()
    {
        using var s = new ViewStage();
        s.Open(s.Lamps);
        s.Complete();
        var builds = new List<SectionPos>();
        s.Builder.Gathering = builds.Add;
        Check(new Int3(8, -24, 8), 1); // in the middle of a section, with rock around it
        Check(new Int3(8, -24, 16), 2);
        Check(new Int3(16, -16, 16), 8);

        void Check(Int3 cell, int sections)
        {
            foreach (MaterialId material in new[] { default, s.Glass, s.Rock })
            {
                builds.Clear();
                if (material.IsAir)
                {
                    s.Voxels.Excavate(cell);
                }
                else
                {
                    s.Voxels.Fill(cell, material); // glass shines, but the rock lets nothing out
                }

                s.Complete();
                Assert.Equal(sections, builds.Count, $"{cell}, {material}");
            }
        }
    }

    [Test]
    public void InvalidateAllReadsTheLooksAgain()
    {
        using var s = new ViewStage();
        byte tint = 1, opacity = 15;
        var looks = new BlockLooks(
            (in CellInfo c) => s.Looks.Appearance(in c) with { Tint = tint },
            (in CellInfo c) => c.Material.IsAir ? default : new LightProps(0, opacity));
        s.Open(looks);
        s.Complete();
        s.CheckMeshes(looks);
        (tint, opacity) = (2, 1);
        s.View.InvalidateAll();
        Assert.Equal(100, s.View.ResidentCount, "the old meshes stay for now");
        Assert.False(s.View.IsComplete);
        s.Complete();
        s.CheckMeshes(looks);
        Assert.InRange(s.View.Light!.SkyLight(new Int3(8, 2, 8)), 1, 14);
    }

    [Test]
    public void MarginIsUpToDateOrEmpty()
    {
        using var s = new ViewStage();
        s.Options = s.Options with { UnloadMargin = 2 };
        byte tint = 1;
        var looks = new BlockLooks((in CellInfo c) => s.Looks.Appearance(in c) with { Tint = tint }, s.Looks.Light);
        s.Open(looks);
        s.Complete();
        s.Eye = new Double3(40, 10, 8);
        s.Complete();
        Assert.Equal(35 * 4, s.View.ResidentCount);
        s.CheckMeshes(looks);

        // Light in the margin is solved again only when the viewer comes back.
        s.Streamer.InvalidateColumn(-1, 0);
        s.Complete();
        s.CheckMeshes(looks);
        s.Voxels.Fill(new Int3(-20, 9, 16), s.Soil);
        s.Voxels.Fill(new Int3(-1, 9, 40), s.Soil);
        s.Complete();
        s.CheckMeshes(looks);
        tint = 2;
        s.View.InvalidateAll();
        s.Complete();
        Assert.Equal(25 * 4, s.View.ResidentCount);
        s.CheckMeshes(looks);
        s.Eye = new Double3(8, 10, 8);
        s.Complete();
        s.CheckMeshes(looks);
        s.CheckLight();
    }

    [Test]
    public void LampRemovedOutOfSightLeavesNoLight()
    {
        using var s = new ViewStage();
        var lamp = new Int3(48, 12, 8);
        s.Voxels.Fill(lamp, s.Glass);
        s.Open(s.Lamps);
        s.Complete();
        Assert.Equal(13, s.View.Light!.BlockLight(new Int3(47, 12, 8)));
        s.Eye = new Double3(-24, 10, 8);
        s.Complete();
        Assert.False(s.View.Light.IsColumnLit(3, 0));
        Assert.True(s.View.Light.IsColumnLit(2, 0));
        s.Voxels.Excavate(lamp);
        s.Eye = new Double3(8, 10, 8);
        s.Complete();
        s.CheckLight(s.Lamps);
        s.CheckMeshes(s.Lamps);
    }

    [Test]
    public void LampRemovedWhileItsSurroundingsAreDropped()
    {
        using var s = new ViewStage();
        s.Options = s.Options with { LightMs = 0 };
        var lamps = new[] { new Int3(-1, 12, 8), new Int3(20, 12, 8), new Int3(50, 12, 8) };
        foreach (Int3 lamp in lamps)
        {
            s.Voxels.Fill(lamp, s.Glass);
        }

        s.Open(s.Lamps);
        s.Complete();
        s.Voxels.Excavate(lamps[0]);
        s.Voxels.Excavate(lamps[1]);
        s.Streamer.InvalidateColumn(-2, 0);
        s.Complete();
        s.CheckLight(s.Lamps);
        s.CheckMeshes(s.Lamps);

        // The same when the viewer leaves in this moment: column 3 goes, column 2 stays.
        s.Voxels.Excavate(lamps[2]);
        s.Eye = new Double3(-24, 10, 8);
        s.Step(s.Eye);
        s.Eye = new Double3(8, 10, 8);
        s.Complete();
        s.CheckLight(s.Lamps);
        s.CheckMeshes(s.Lamps);
    }

    [Test]
    public void ThrowingLightDelegateDoesNotStopTheView()
    {
        using var s = new ViewStage();
        s.Voxels.Fill(new Int3(8, 12, 8), s.Glass);
        s.Voxels.Fill(new Int3(24, 12, 8), s.Glass);
        MaterialId glass = s.Glass;
        s.Open(new BlockLooks(s.Looks.Appearance,
            (in CellInfo c) => c.Material == glass ? throw new InvalidOperationException("test") : s.Looks.Light!(in c)));
        s.Complete();
        Assert.Equal(1, s.Log.Lines.Count, "logged once");
        s.CheckLight(); // glass is clear there too
        s.CheckMeshes(s.Looks);
    }

    [Test]
    public void ColumnsThatAreNotReadyAnyMoreLeaveTheQueue()
    {
        using var s = new ViewStage(terrain: false, workers: 1);
        bool ready = true;
        s.Ready = (_, _) => ready;
        s.Options = s.Options with { GatherMs = 10_000 };
        s.Open(s.Dark);
        using var gate = new ManualResetEventSlim();
        s.Builder.Building = _ => gate.Wait();
        s.Step(s.Eye);
        Assert.True(s.View.QueueLength > 90);
        ready = false;
        gate.Set();
        s.Until(() => s.View.QueueLength == 0 && s.View.InFlight == 0, "empty");
        ready = true;
        s.Complete();
        s.CheckMeshes(s.Dark);
    }

    [Test(Category = "slow")]
    public void EverythingAtOnceEndsCurrent()
    {
        for (int seed = 1; seed <= 3; seed++)
        {
            using var s = new ViewStage();
            s.Options = s.Options with { LightMs = 0, UnloadMargin = seed % 3 };
            s.Open(s.Lamps);
            s.View.LeaveMs = seed % 2;
            s.Streamer.LeaveMs = seed % 2;
            var random = new Random(seed);
            for (int i = 0; i < 1500; i++)
            {
                (int x, int z) = ((int)s.Eye.X + random.Next(-90, 90), (int)s.Eye.Z + random.Next(-90, 90));
                switch (random.Next(10))
                {
                    case < 4:
                        s.Voxels.Fill(new Int3(x, random.Next(-32, 32), z), random.Next(2) == 0 ? s.Glass : s.Soil);
                        break;
                    case < 8:
                        s.Voxels.Excavate(new Int3(x, random.Next(-12, 12), z));
                        break;
                    case 8 when random.Next(8) == 0:
                        s.Voxels.RevertColumn(x, z);
                        break;
                    case 9 when random.Next(12) == 0:
                        s.Eye += new Double3(random.Next(2) == 0 ? 900 : -900, 0, 0); // often back to where it was
                        break;
                    case 9 when random.Next(6) == 0:
                        s.Eye += new Double3(random.Next(-40, 40), 0, random.Next(-40, 40));
                        break;
                }

                if (i % 4 == 0)
                {
                    s.Step(s.Eye);
                }

                if (i % 300 == 299)
                {
                    s.Complete();
                    s.CheckLight(s.Lamps);
                    s.CheckMeshes(s.Lamps);
                }
            }
        }
    }

    [Test]
    public void RandomEditsEndCurrent()
    {
        using var s = new ViewStage();
        s.Open(s.Looks);
        s.Complete();
        var random = new Random(11);
        for (int i = 0; i < 600; i++)
        {
            var cell = new Int3(random.Next(-32, 48), random.Next(-32, 32), random.Next(-32, 48));
            switch (random.Next(4))
            {
                case 0:
                    s.Voxels.Fill(cell, s.Soil);
                    break;
                case 1:
                    s.Voxels.Fill(cell, s.Glass);
                    break;
                default:
                    s.Voxels.Excavate(cell);
                    break;
            }

            if (i % 3 == 0)
            {
                s.Step(s.Eye);
            }

            if (i % 150 == 149)
            {
                s.Complete();
                s.CheckLight();
                s.CheckMeshes(s.Looks);
            }
        }
    }

    [Test]
    public void RadiusCanChange()
    {
        using var s = new ViewStage();
        s.Open(s.Looks);
        s.Complete();
        s.Streamer.Radius = 4;
        Assert.False(s.View.IsComplete);
        s.Complete();
        Assert.Equal(81 * 4, s.View.ResidentCount);
        s.CheckMeshes(s.Looks);
        s.Streamer.Radius = 2;
        s.Complete();
        Assert.Equal(49 * 4, s.View.ResidentCount, "with a margin of one chunk");
        s.CheckMeshes(s.Looks);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.Radius = 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Streamer.Radius = 7);
        Assert.Equal(2, s.Streamer.Radius);
    }

    [Test]
    public void FullTerrainCacheGivesUpTheMarginFirst()
    {
        // Exactly the 9 x 9 columns a radius of 2 needs.
        using var s = new ViewStage(capacity: 81);
        s.Options = s.Options with { UnloadMargin = 3 };
        s.Open(s.Looks);
        for (int i = 0; i < 6; i++)
        {
            s.Complete();
            s.CheckMeshes(s.Looks);
            s.Eye += new Double3(16, 0, i * 5);
        }

        Assert.True(s.Log.Lines.IsEmpty);

        using var small = new ViewStage(capacity: 80);
        Assert.Throws<ArgumentException>(() => new ColumnStreamer(small.Voxels, small.Jobs, (_, _) => true, 2));
    }

    [Test]
    public void NearestSectionsComeFirst()
    {
        using var s = new ViewStage(terrain: false, workers: 1);
        var order = new List<SectionPos>();
        s.Open(s.Dark);
        s.Builder.Gathering = order.Add;
        s.Complete();
        double last = 0;
        foreach (SectionPos at in order)
        {
            double distance = (new Double3((at.Cx * 16) + 8, (at.Sy * 16) + 8, (at.Cz * 16) + 8) - s.Eye).Length;
            Assert.True(distance >= last - 1e-9);
            last = distance;
        }

        Assert.Equal(100, order.Count);
    }

    [Test]
    public void OddPositionsAreHarmless()
    {
        using var s = new ViewStage(terrain: false);
        s.Open(s.Dark);
        s.Step(new Double3(double.NaN, 0, 0));
        Assert.Equal(0, s.View.QueueLength + s.View.InFlight);
        s.Complete();
        s.Step(new Double3(double.PositiveInfinity, 0, 0));
        Assert.True(s.View.IsComplete);
        s.Eye = new Double3(1e30, -1e30, -1e30);
        s.Step(s.Eye);
        s.Eye = new Double3(8, 10, 8);
        s.Complete();
        s.CheckMeshes(s.Dark);
        s.View.Invalidate(new Int3(int.MaxValue, int.MinValue, int.MinValue));
        s.Complete();
    }

    [Test]
    public void OneSlowItemEndsTheWorkOfAnUpdate()
    {
        using var s = new ViewStage();
        s.Options = s.Options with { FrameMs = 5, LightMs = 1000, GatherMs = 1000, UploadMs = 1000 };
        s.Open(s.Looks);
        s.Builder.BuildAll = true;
        int gathered = 0, most = 0, updates = 0;
        s.Builder.Gathering = _ =>
        {
            gathered++;
            Thread.Sleep(8);
        };
        s.Sink.Setting = () => Thread.Sleep(8);
        long start = Stopwatch.GetTimestamp();
        while (!s.View.IsComplete)
        {
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, "not complete");
            (int gatheredBefore, int shownBefore) = (gathered, s.Sink.SetCount);
            s.Step(s.Eye);
            most = Math.Max(most, Math.Max(gathered - gatheredBefore, s.Sink.SetCount - shownBefore));
            updates++;
        }

        Assert.True(most == 1 && updates >= 100, $"{most} at a time in {updates} updates");
        s.CheckMeshes(s.Looks);
    }

    [Test]
    public void OptionsAreChecked()
    {
        using var s = new ViewStage();
        WorldViewOptions good = s.Options;
        foreach (WorldViewOptions bad in new[]
        {
            good with { UnloadMargin = -1 }, good with { UnloadMargin = 17 },
            good with { LightMs = -1 }, good with { GatherMs = double.NaN }, good with { UploadMs = -0.1 }, good with { FrameMs = double.NaN },
        })
        {
            s.Options = bad;
            Assert.Throws<ArgumentOutOfRangeException>(() => s.Open(s.Dark));
        }

        using (var attached = new ColumnStreamer(s.Voxels, null, (_, _) => true, 2))
        {
            Assert.Throws<ArgumentException>(() => new WorldView(new FakeSink(), attached, s.Dark, good));
        }

        s.Options = good with { LightMs = 0, GatherMs = 0, UploadMs = 0 };
        s.Open(s.Looks);
        s.Complete();
    }
}
