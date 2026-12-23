using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Storage.Tests;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Hosting.Tests;

/// <summary>Saves that run beside the ticks: what they contain, what happens meanwhile, and what a failure leaves behind.</summary>
public static class HostingBackgroundSaveTests
{
    private static readonly Int3 First = new(1, 5, 1);
    private static readonly Int3 Second = new(2, 5, 1);
    private static readonly BlockStateId Stone = new(1);

    [Test]
    public static void ASaveHasTheStateOfItsStartAndTheWorldGoesOn()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.");
            using var world = new HostedWorld(options with { FileSystem = files });
            world.SetBlock(First, Stone);
            lock (files.Gate)
            {
                world.BeginSave();
                Assert.True(world.IsSaving);
                world.Voxels.SetBlock(Second, Stone);
                for (int i = 0; i < 20; i++) world.Tick();
                Assert.True(world.IsSaving, "the disk stands still");
                Assert.Equal(1, world.UnsavedRegionCount);
            }

            Finish(world);
            Assert.Equal(1, world.LastSaveStagedRegionCount);
            Assert.Equal(1, world.UnsavedRegionCount, "the second block is newer than the save");
            Assert.Equal((true, false), Stored(options));
            world.BeginSave();
            Finish(world);
            Assert.Equal(0, world.UnsavedRegionCount);
            Assert.Equal((true, true), Stored(options));
            world.BeginSave();
            Assert.False(world.IsSaving, "nothing to write");
        });
    }

    [Test]
    public static void ALoadedRegionIsNotWrittenWithoutAChange()
    {
        WithRoot(options =>
        {
            using (var world = new HostedWorld(options)) world.SetBlock(First, Stone);
            using var again = new HostedWorld(options);
            Assert.True(again.EnsureLoaded(First));
            again.SaveAll();
            Assert.Equal(0, again.LastSaveStagedRegionCount);
        });
    }

    [Test]
    public static void ChangesOfAFailedSaveStayAndTheNextOneWritesThem()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.");
            using var world = new HostedWorld(options with { FileSystem = files });
            world.SetBlock(First, Stone);
            world.StagePlayerRecord(5, [1]);
            files.FailWrites(int.MaxValue);
            world.BeginSave();
            Finish(world);
            Assert.True(world.SaveError is IOException);
            Assert.Equal(1, world.UnsavedRegionCount);
            Assert.Equal(0, world.StagedPlayerCount, "the player does not depend on the region");
            files.FailWrites(0);
            world.BeginSave();
            Finish(world);
            Assert.Null(world.SaveError);
            Assert.Equal(0, world.UnsavedRegionCount);
            Assert.Equal((true, false), Stored(options));
        });
    }

    [Test]
    public static void ARecordThatCannotBeWrittenHoldsBackNothingElse()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "player_0000000000000005");
            using var world = new HostedWorld(options with { FileSystem = files });
            world.SetBlock(First, Stone);
            world.StagePlayerRecord(5, [5]);
            world.StagePlayerRecord(6, [6]);
            files.FailWrites(int.MaxValue);
            world.SaveAll();
            Assert.Equal(0, world.UnsavedRegionCount);
            Assert.False(world.IsPlayerRecordStaged(6));
            Assert.True(world.IsPlayerRecordStaged(5) && world.PlayerSaveError(5) is not null);
            Assert.True(world.TryReadPlayerRecord(5, out byte[]? record) && record![0] == 5, "the newest record is in memory");

            int failed = files.FailedWrites;
            world.SetBlock(Second, Stone);
            world.StagePlayerRecord(6, [7]);
            world.SaveAll();
            Assert.Equal(failed + 1, files.FailedWrites, "a record that failed is tried alone, not with the others");
            Assert.Equal((0, 1), (world.UnsavedRegionCount, world.StagedPlayerCount));

            world.StagePlayerRecord(5, [55]);
            files.FailWrites(0);
            world.StagePlayerRecord(6, [66]);
            world.BeginSavePlayers();
            Finish(world);
            Assert.Equal(0, world.StagedPlayerCount);
            Assert.Null(world.PlayerSaveError(5));
            Assert.True(world.TryReadPlayerRecord(5, out record) && record![0] == 55);
        });
    }

    /// <summary>A save that waits joins one whose parts are being tried again: it writes the newest records, not those of that round.</summary>
    [Test]
    public static void AnExplicitSaveDuringARetryWritesTheNewestRecords()
    {
        for (int ticks = 0; ticks < 12; ticks++)
        {
            int pause = ticks;
            WithRoot(options =>
            {
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "player_0000000000000009");
                using var world = new HostedWorld(options with { FileSystem = files });
                files.FailWrites(int.MaxValue);
                for (ulong pid = 1; pid <= 9; pid++) world.StagePlayerRecord(pid, [1]);
                world.BeginSave();
                for (int i = 0; i < pause; i++)
                {
                    Thread.Sleep(2);
                    world.Tick();
                }

                for (ulong pid = 1; pid <= 9; pid++) world.StagePlayerRecord(pid, [2]);
                world.SaveAll();
                Assert.Equal(1, world.StagedPlayerCount, "after " + pause + " ticks");
                Assert.True(world.IsPlayerRecordStaged(9));
            });
        }
    }

    /// <summary>An item that moves between a chest and a player is never in both or in neither after a crash.</summary>
    [Test]
    public static void AStopAtAnyWriteLeavesPlayerAndWorldAtTheSameMoment()
    {
        bool stopped = true;
        for (int allowed = 0; stopped; allowed++)
        {
            int writes = allowed;
            WithRoot(options =>
            {
                var files = new StoppingFileSystem(new PhysicalFileSystem());
                using (var world = new HostedWorld(options with { FileSystem = files }))
                {
                    world.EnsureLoaded(First);
                    world.StagePlayerRecord(5, [1]);
                    world.SaveAll();
                    world.Voxels.SetBlock(First, Stone);
                    world.StagePlayerRecord(5, [2]);
                    files.StopAfter(writes);
                    world.BeginSave();
                    Finish(world);
                }

                stopped = files.Stopped;
                using var after = new HostedWorld(options);
                after.EnsureLoaded(First);
                Assert.True(after.TryReadPlayerRecord(5, out byte[]? record));
                Assert.Equal(after.Voxels.Cell(First).Block == Stone, record![0] == 2, "after " + writes + " writes");
                Assert.True(stopped || record[0] == 2);
            });
            Assert.True(allowed < 100);
        }
    }

    /// <summary>A save that has to wait for the one before copies players and world later, but both at the same moment.</summary>
    [Test]
    public static void ASaveThatWaitsTakesPlayerAndWorldTogether()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "none");
            using var world = new HostedWorld(options with { FileSystem = files });
            byte state = 1;
            world.Capturing += () => world.StagePlayerRecord(5, [state]);
            int refused = 0;
            world.Capturing += () =>
            {
                Assert.Throws<InvalidOperationException>(world.SaveAll);
                Assert.Throws<InvalidOperationException>(world.Tick);
                Assert.Throws<InvalidOperationException>(() => world.EnsureLoaded(new Int3(5000, 0, 0)));
                refused++;
            };
            world.EnsureLoaded(First);
            lock (files.Gate)
            {
                world.BeginSave();
                world.Voxels.SetBlock(First, Stone);
                state = 2;
                world.BeginSave();
                for (int i = 0; i < 5; i++) world.Tick();
                world.Voxels.SetBlock(Second, Stone);
                state = 3;
            }

            Finish(world);
            Assert.True(world.TryReadPlayerRecord(5, out byte[]? record));
            Assert.Equal(0, world.StagedPlayerCount);
            Assert.Equal((true, true), Stored(options));
            Assert.Equal(3, (int)record![0]);
            Assert.Equal(2, refused, "a handler cannot save, tick or load");
        });
    }

    /// <summary>With a handler, players are staged again for each try. A save still ends, and tells what is missing.</summary>
    [Test]
    public static void ASaveWithAHandlerEndsWhenACommitFails()
    {
        foreach (string part in new[] { "r.", "manifest" })
        {
            WithRoot(options =>
            {
                var files = new FlakyFileSystem(new PhysicalFileSystem(), part);
                using var world = new HostedWorld(options with { FileSystem = files });
                int raised = 0;
                world.Capturing += () =>
                {
                    raised++;
                    world.StagePlayerRecord(5, [1]);
                    world.StagePlayerRecord(6, [1]);
                };
                if (part == "r.")
                {
                    // The region can never be written: two tries with it, and the players on their own.
                    world.SetBlock(First, Stone);
                    files.FailWrites(int.MaxValue);
                    Assert.Throws<IOException>(world.SaveAll);
                    Assert.Equal((2, 2), (raised, files.FailedWrites));
                    Assert.Equal(1, world.UnsavedRegionCount);
                }
                else
                {
                    // Nothing changed in the world, so there is nothing to try again after the players.
                    files.FailWrites(1);
                    world.SaveAll();
                    Assert.Equal(1, raised);
                }

                Assert.Equal(0, world.StagedPlayerCount);
                Assert.Null(world.PlayerSaveProblem);
                files.FailWrites(0);
                world.SaveAll();
                Assert.Equal(0, world.UnsavedRegionCount);
            });
        }
    }

    /// <summary>A region that leaves memory between two saves takes the players along. A bad player file does not keep it.</summary>
    [Test]
    public static void ALeavingRegionIsStoredWithThePlayers()
    {
        foreach (bool broken in new[] { false, true })
        {
            WithRoot(options =>
            {
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "player_0000000000000005");
                using var world = new HostedWorld(options with { FileSystem = files, Residency = HostingEntitySaveTests.Eager() });
                byte state = 1;
                world.Capturing += () => world.StagePlayerRecord(5, [state]);
                world.Capturing += () => world.StagePlayerRecord(6, [state]);
                world.EnsureLoaded(First);
                world.SaveAll();
                if (broken) files.FailWrites(int.MaxValue);
                world.Voxels.SetBlock(First, Stone);
                state = 2;
                world.SetFocus([new Double3(5000, 0, 5000)]);
                for (int i = 0; i < 40; i++) world.Tick();
                Until(world, () => !world.IsRegionResident(default) && world.PendingWriteback == 0 && !world.IsSaving);
                Assert.Equal((true, false), Stored(options));
                Assert.False(world.IsPlayerRecordStaged(6));
                Assert.Equal(broken, world.IsPlayerRecordStaged(5));
                Assert.Equal(broken, world.PlayerSaveError(5) is not null);
                Assert.True(world.TryReadPlayerRecord(6, out byte[]? record) && record![0] == 2);
                files.FailWrites(0);
            });
        }
    }

    [Test]
    public static void ARegionThatIsEditedDuringItsLastWriteIsWrittenAgain()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.");
            using (var world = new HostedWorld(options with { FileSystem = files, Residency = HostingEntitySaveTests.Eager() }))
            {
                world.SetBlock(First, Stone);
                world.SetFocus([new Double3(5000, 0, 5000)]);
                lock (files.Gate)
                {
                    for (int i = 0; i < 40; i++) world.Tick();
                    Assert.Equal(1, world.PendingWriteback, "precondition: the region is on its way out");
                    world.Voxels.SetBlock(Second, Stone);
                    for (int i = 0; i < 5; i++) world.Tick();
                    Assert.Equal(Stone, world.Voxels.Cell(Second).Block);
                }

                Until(world, () => world.PendingWriteback == 0);
                Assert.Equal(0, world.UnsavedRegionCount);
                Assert.True(world.Voxels.Cell(First).Block.IsNone, "the region left memory");
            }

            Assert.Equal((true, true), Stored(options));
        });
    }

    /// <summary>Prints what a save costs the tick that starts it, the longest tick after it, and a save that waits.</summary>
    [Test(Category = "slow")]
    public static void SaveCost()
    {
        foreach (int side in new[] { 1, 3, 6 })
        {
            WithRoot(options =>
            {
                using var world = new HostedWorld(options);
                Edit(world, side, 4);
                world.SaveAll();
                double[] begin = new double[5], tick = new double[5], wait = new double[5];
                for (int run = 0; run < begin.Length; run++)
                {
                    Edit(world, side, 5 + run);
                    long start = Stopwatch.GetTimestamp();
                    world.BeginSave();
                    begin[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    while (world.IsSaving)
                    {
                        Thread.Sleep(1);
                        start = Stopwatch.GetTimestamp();
                        world.Tick();
                        tick[run] = Math.Max(tick[run], Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    }

                    Assert.Equal(side * side, world.LastSaveStagedRegionCount);
                    Edit(world, side, 15 + run);
                    start = Stopwatch.GetTimestamp();
                    world.SaveAll();
                    wait[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }

                Array.Sort(begin);
                Array.Sort(tick);
                Array.Sort(wait);
                Console.WriteLine($"    {side * side} regions: start {begin[2]:0.0} ms, longest tick {tick[2]:0.0} ms, waiting {wait[2]:0.0} ms");
            });
        }

        static void Edit(HostedWorld world, int side, int y)
        {
            for (int x = 0; x < side * WorldLayout.RegionCells; x += WorldLayout.ChunkSize)
            {
                for (int z = 0; z < side * WorldLayout.RegionCells; z += WorldLayout.ChunkSize) world.SetBlock(new Int3(x, y, z), Stone);
            }
        }
    }

    private static void Finish(HostedWorld world) => Until(world, () => !world.IsSaving);

    private static void Until(HostedWorld world, Func<bool> done)
    {
        var limit = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(limit.Elapsed.TotalSeconds < 20, "the save does not end");
            world.Tick();
            Thread.Sleep(1);
        }
    }

    /// <summary>Which of the two blocks are on disk, as after a crash at this moment.</summary>
    private static (bool First, bool Second) Stored(HostedWorldOptions options)
    {
        string copy = options.Root + "-copy";
        try
        {
            foreach (string file in Directory.GetFiles(options.Root, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == "world.lock") continue;
                string target = Path.Combine(copy, Path.GetRelativePath(options.Root, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            using var world = new HostedWorld(options with { Root = copy, FileSystem = null });
            Assert.True(world.EnsureLoaded(First));
            return (world.Voxels.Cell(First).Block == Stone, world.Voxels.Cell(Second).Block == Stone);
        }
        finally
        {
            if (Directory.Exists(copy)) Directory.Delete(copy, recursive: true);
        }
    }

    private static void WithRoot(Action<HostedWorldOptions> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-background-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(HostingPersistenceTests.OptionsForRoot(root) with { BlockOnWrites = false });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
