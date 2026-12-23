using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Corrupt regions are quarantined, transient IO failures are retried, and load accounting is exposed.</summary>
public static class HostingQuarantineTests
{
    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-quarantine-" + Guid.NewGuid().ToString("N"));
    }

    private static void FocusAndTick(HostedWorld world, Int3 cell, int ticks)
    {
        world.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
        for (int i = 0; i < ticks; i++)
        {
            world.Tick();
        }
    }

    private static string RegionFile(string root, string prefix)
    {
        string dir = Path.Combine(root, "regions");
        foreach (string file in Directory.GetFiles(dir))
        {
            if (Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal))
            {
                return file;
            }
        }

        throw new InvalidOperationException("no region file with prefix " + prefix);
    }

    private static void DeleteRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    /// <summary>A region whose file is corrupt is quarantined: other regions still load and the file is never overwritten.</summary>
    [Test]
    public static void CorruptRegionIsQuarantinedAndNeverOverwritten()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = HostingPersistenceTests.OptionsForRoot(root);
            var cellA = new Int3(1, 5, 1);
            var cellB = new Int3(200, 5, 1);
            using (var world = new HostedWorld(options))
            {
                FocusAndTick(world, cellA, 10);
                world.Voxels.SetBlock(cellA, new BlockStateId(1));
                FocusAndTick(world, cellB, 10);
                world.Voxels.SetBlock(cellB, new BlockStateId(1));
            }

            string file = RegionFile(root, "r.0.0.");
            byte[] bytes = File.ReadAllBytes(file);
            bytes[bytes.Length / 2] ^= 0xFF;
            File.WriteAllBytes(file, bytes);
            byte[] corrupted = File.ReadAllBytes(file);

            using (var world = new HostedWorld(options))
            {
                FocusAndTick(world, cellA, 10);
                Assert.True(world.Quarantined.Contains(new RegionPos(0, 0)));

                FocusAndTick(world, cellB, 10);
                Assert.Equal(1, (int)world.Voxels.Cell(cellB).Block.Value);

                for (int i = 0; i < 5; i++)
                {
                    world.Tick();
                }

                world.SaveAll();
                Assert.True(world.Quarantined.Contains(new RegionPos(0, 0)));
            }

            byte[] after = File.ReadAllBytes(file);
            Assert.Equal(corrupted.Length, after.Length);
            for (int i = 0; i < after.Length; i++)
            {
                Assert.Equal(corrupted[i], after[i]);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary>Transient read and write failures are retried on later ticks and no data is lost.</summary>
    [Test]
    public static void TransientIoFailuresAreRetriedWithoutDataLoss()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions plain = HostingPersistenceTests.OptionsForRoot(root);
            var cellA = new Int3(1, 5, 1);
            var cellC = new Int3(2, 5, 2);
            using (var world = new HostedWorld(plain))
            {
                FocusAndTick(world, cellA, 10);
                world.Voxels.SetBlock(cellA, new BlockStateId(1));
            }

            var flaky = new FlakyFileSystem(new PhysicalFileSystem(), ".rsr", failReads: 2, failWrites: 2);
            HostedWorldOptions faulty = plain with { FileSystem = flaky };
            using (var world = new HostedWorld(faulty))
            {
                bool loaded = false;
                world.SetFocus(new List<Double3> { new Double3(cellA.X, cellA.Y, cellA.Z) });
                for (int i = 0; i < 200 && !loaded; i++)
                {
                    world.Tick();
                    loaded = world.Voxels.Cell(cellA).Block.Value == 1;
                }

                Assert.True(loaded);
                Assert.Equal(2, flaky.FailedReads);

                world.Voxels.SetBlock(cellC, new BlockStateId(1));
                for (int i = 0; i < 200; i++)
                {
                    world.Tick();
                    try
                    {
                        world.SaveAll();
                    }
                    catch (IOException)
                    {
                        // Injected transient failure; the region stays on writeback and is retried.
                    }

                    if (world.PendingWriteback == 0 && flaky.FailedWrites >= 2)
                    {
                        break;
                    }
                }

                Assert.Equal(2, flaky.FailedWrites);
                Assert.Equal(0, world.PendingWriteback);
            }

            using (var world = new HostedWorld(plain))
            {
                FocusAndTick(world, cellA, 10);
                Assert.Equal(1, (int)world.Voxels.Cell(cellA).Block.Value);
                FocusAndTick(world, cellC, 10);
                Assert.Equal(1, (int)world.Voxels.Cell(cellC).Block.Value);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary>Loaded region accounting reports non-zero bytes once a persisted region is resident.</summary>
    [Test]
    public static void LoadedBytesReportsResidentRegionData()
    {
        string root = NewRoot();
        try
        {
            HostedWorldOptions options = HostingPersistenceTests.OptionsForRoot(root);
            var cell = new Int3(1, 5, 1);
            using (var world = new HostedWorld(options))
            {
                FocusAndTick(world, cell, 10);
                world.Voxels.SetBlock(cell, new BlockStateId(1));
            }

            using (var world = new HostedWorld(options))
            {
                FocusAndTick(world, cell, 10);
                Assert.True(world.LoadedBytes > 0);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }
}
