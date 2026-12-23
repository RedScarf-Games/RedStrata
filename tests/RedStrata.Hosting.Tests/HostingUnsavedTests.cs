using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities.Serialization;
using RedStrata.Physics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>What counts as unsaved, storage failures, and edited regions that stay in play.</summary>
public static class HostingUnsavedTests
{
    private static readonly Int3 Cell = new(1, 5, 1);
    private static readonly RegionPos Region = new(0, 0);

    [Test]
    public static void SetFocusReachesASynchronousLoadBeforeTheNextTick()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options);
            world.SetFocus([new Double3(5000, 0, 5000)]);
            world.EnsureLoaded(Cell); // applies residency with the current viewers
            Assert.True(world.IsRegionResident(WorldLayout.RegionOfCell(5000, 5000)), "the viewer was still at its old place");
            Assert.False(world.IsRegionResident(new RegionPos(-1, -1)), "a viewer was left at the origin");
        });
    }

    [Test]
    public static void EditsAreUnsavedUntilASaveSucceeds()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options);
            world.EnsureLoaded(Cell);
            Assert.Equal(0, world.UnsavedRegionCount);
            world.Voxels.SetBlock(Cell, new BlockStateId(1));
            world.Voxels.SetBlock(new Int3(900, 5, 1), new BlockStateId(1)); // waits for its region
            Assert.Equal(2, world.UnsavedRegionCount);
            world.Tick();
            Assert.Equal(2, world.UnsavedRegionCount);
            world.SaveAll();
            Assert.Equal(0, world.UnsavedRegionCount);
            world.Tick();
            world.SaveAll();
            Assert.Equal(0, world.LastSaveStagedRegionCount, "a saved region is not written again");
        });
    }

    /// <summary>Fluid reacts to edits beside it and in it, whichever call makes them, and also when they waited for their region.</summary>
    [Test]
    public static void EditsWakeTheFluidBesideThem()
    {
        var source = new Int3(20, 0, 20);
        Int3 wall = source + new Int3(1, 0, 0);
        var openings = new Action<HostedWorld>[]
        {
            w => w.Voxels.Excavate(wall),
            w => w.Voxels.SetColumn(wall.X, wall.Z, [TerrainSpan.Make(w.Voxels.Layout.MinY, 0, FormatWorld.Material(w.Voxels.Materials, "fix:rock"), default)]),
        };
        for (int way = 0; way <= openings.Length; way++)
        {
            int current = way;
            WithRoot(at =>
            {
                HostedWorldOptions options = FormatWorld.Options(at.Root);
                using (var world = new HostedWorld(options))
                {
                    Assert.True(world.EnsureLoaded(source));
                    MaterialId rock = FormatWorld.Material(world.Voxels.Materials, "fix:rock");
                    MaterialId water = FormatWorld.Material(world.Voxels.Materials, "fix:water");
                    for (int x = -1; x <= 1; x++)
                    {
                        for (int z = -1; z <= 1; z++) world.Voxels.SetSpan(source + new Int3(x, 0, z), rock, default);
                    }

                    world.Voxels.Excavate(source);
                    world.FluidSimulator.AddSource(source, water);
                    Run(world);
                    Assert.Equal(1, world.FluidSimulator.Levels.Count);
                    Assert.Equal(0, world.FluidSimulator.Pending);
                    if (current < openings.Length)
                    {
                        openings[current](world);
                        Run(world);
                        Assert.Equal(water, world.Voxels.Cell(wall).Fluid);
                        world.Voxels.Fill(source, rock);
                        Run(world);
                        Assert.Equal(0, world.FluidSimulator.Levels.Count, "it flows without its source");
                        Assert.True(world.Voxels.Cell(wall).Fluid.IsAir);
                        return;
                    }
                }

                using var reopened = new HostedWorld(options);
                reopened.Voxels.Excavate(wall);
                Assert.True(reopened.EnsureLoaded(source));
                Run(reopened);
                Assert.False(reopened.Voxels.Cell(wall).Fluid.IsAir, "the edit was made before the region was loaded");
            });
        }

        static void Run(HostedWorld world)
        {
            world.SetFocus([new Double3(20, 5, 20)]);
            for (int i = 0; i < 400; i++) world.Tick();
        }
    }

    /// <summary>Column edits must reach the next save, with or without a tick between, and be written once.</summary>
    [Test]
    public static void ColumnEditsAreSavedAfterAnEarlierSave()
    {
        WithRoot(options =>
        {
            foreach (bool tick in new[] { false, true })
            {
                using (var world = new HostedWorld(options))
                {
                    world.EnsureLoaded(Cell);
                    world.Voxels.SetSpan(Cell, new MaterialId(1), default);
                    world.SaveAll();
                    world.Voxels.RevertColumn(Cell.X, Cell.Z);
                    Assert.Equal(1, world.UnsavedRegionCount);
                    if (tick) world.Tick();
                    world.SaveAll();
                    Assert.Equal(1, world.LastSaveStagedRegionCount);
                    world.Tick();
                    world.SaveAll();
                    Assert.Equal(0, world.LastSaveStagedRegionCount);
                }

                using var reopened = new HostedWorld(options);
                reopened.EnsureLoaded(Cell);
                Assert.True(reopened.Voxels.Cell(Cell).Material.IsAir, "tick between: " + tick);
            }
        });
    }

    /// <summary>Writes that change nothing create a chunk in a region that was never loaded. Its stored chunks must stay.</summary>
    [Test]
    public static void SilentWritesDoNotReplaceARegionThatWasNeverLoaded()
    {
        var stored = new Int3(5000, 20, 5000);
        var other = new Int3(5020, 30, 5020);
        var writes = new Action<HostedWorld>[]
        {
            w => w.Voxels.SetBlock(other, default),
            w => w.Voxels.SetSpan(other, default, default),
        };
        foreach (Action<HostedWorld> write in writes)
        {
            WithRoot(options =>
            {
                using (var world = new HostedWorld(options))
                {
                    world.EnsureLoaded(stored);
                    world.Voxels.SetBlock(stored, new BlockStateId(1));
                }

                using (var world = new HostedWorld(options))
                {
                    write(world);
                    world.SaveAll();
                    Assert.Equal(0, world.UnsavedRegionCount);
                }

                using var reopened = new HostedWorld(options);
                reopened.EnsureLoaded(stored);
                Assert.Equal(1, (int)reopened.Voxels.Cell(stored).Block.Value);
            });
        }
    }

    /// <summary>Column and object edits cannot wait for their region. They are refused before they change anything, not lost.</summary>
    [Test]
    public static void ColumnAndObjectEditsNeedTheirRegion()
    {
        var edits = new Action<HostedWorld>[]
        {
            w => w.Voxels.SetColumn(Cell.X, Cell.Z, [TerrainSpan.Make(2, 9, new MaterialId(1), default)]),
            w => w.Voxels.RevertColumn(Cell.X, Cell.Z),
            w => w.Voxels.AddObject(Cell, 7),
            w => w.Voxels.RemoveObject(Cell, 7),
        };
        WithRoot(options =>
        {
            using (var world = new HostedWorld(options with { Residency = HostingEntitySaveTests.Eager() }))
            {
                string[] calls = ["SetColumn", "RevertColumn", "AddObject", "RemoveObject"];
                for (int i = 0; i < edits.Length; i++)
                {
                    string message = Assert.Throws<InvalidOperationException>(() => edits[i](world)).Message;
                    Assert.True(message.StartsWith(calls[i] + " in region " + Region, StringComparison.Ordinal)
                        && message.Contains("EnsureLoaded", StringComparison.Ordinal), message);
                }

                Assert.Equal(0, world.Voxels.ChunkCount);
                world.EnsureLoaded(Cell);
                edits[0](world);
                edits[2](world);
                for (int i = 0; i < 100; i++) world.Tick();
                Assert.False(world.IsRegionResident(Region), "precondition: the region left memory");
                Assert.Throws<InvalidOperationException>(() => edits[1](world));
            }

            using var reopened = new HostedWorld(options);
            reopened.EnsureLoaded(Cell);
            Assert.Equal(1, (int)reopened.Voxels.Cell(Cell).Material.Value);
            Assert.Equal(7, reopened.Voxels.Cell(Cell).ObjectId);
        });
    }

    /// <summary>
    /// Up to three direct edits of a cell, in every order, over every stored content. Made before the region is loaded, they
    /// must give what they give in a loaded region.
    /// </summary>
    [Test]
    public static void WaitingEditsDoWhatTheirCallsMean()
    {
        var stone = new MaterialId(1);
        var water = new MaterialId(2);
        var block = new BlockStateId(1);
        var edits = new (string Name, Action<VoxelWorld, Int3> Do)[]
        {
            ("block", (w, c) => w.SetBlock(c, block)),
            ("no block", static (w, c) => w.SetBlock(c, default)),
            ("stone", (w, c) => w.SetSpan(c, stone, default)),
            ("water", (w, c) => w.SetSpan(c, default, water)),
            ("air", static (w, c) => w.SetSpan(c, default, default)),
            ("fill stone", (w, c) => w.Fill(c, stone)),
            ("fill air", static (w, c) => w.Fill(c, default)),
            ("excavate", static (w, c) => w.Excavate(c)),
        };
        var cases = new List<int[]>();
        for (int a = 0; a < edits.Length; a++)
        {
            cases.Add([a]);
            for (int b = 0; b < edits.Length; b++)
            {
                cases.Add([a, b]);
                for (int c = 0; c < edits.Length; c++) cases.Add([a, b, c]);
            }
        }

        // One column for each case and stored content.
        Int3 CellOf(int index, int stored) => new((index * 4 + stored) % 128, 5, (index * 4 + stored) / 128);

        WithRoot(options =>
        {
            var materials = new MaterialRegistry();
            materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid));
            materials.RegisterMaterial("test:water", MaterialFlags.Fluid);
            materials.Freeze();
            options = options with { Materials = materials };
            using (var world = new HostedWorld(options))
            {
                world.EnsureLoaded(Cell);
                for (int i = 0; i < cases.Count; i++)
                {
                    world.Voxels.SetSpan(CellOf(i, 1), stone, water);
                    world.Voxels.SetBlock(CellOf(i, 2), block);
                    world.Voxels.SetSpan(CellOf(i, 3), stone, water);
                    world.Voxels.SetBlock(CellOf(i, 3), block);
                }
            }

            using var waiting = new HostedWorld(options);
            Edit(waiting);
            Assert.True(waiting.EnsureLoaded(Cell));
            CopyFolder(options.Root, options.Root + "-loaded");
            try
            {
                using var loaded = new HostedWorld(options with { Root = options.Root + "-loaded" });
                Assert.True(loaded.EnsureLoaded(Cell));
                Edit(loaded);
                for (int i = 0; i < cases.Count; i++)
                {
                    for (int stored = 0; stored < 4; stored++)
                    {
                        Int3 cell = CellOf(i, stored);
                        string at = string.Join(", ", Array.ConvertAll(cases[i], e => edits[e].Name)) + " over content " + stored;
                        Assert.Equal(loaded.Voxels.Cell(cell), waiting.Voxels.Cell(cell), at);
                        loaded.Voxels.SetBlock(cell, default);
                        waiting.Voxels.SetBlock(cell, default);
                        Assert.Equal(loaded.Voxels.Cell(cell), waiting.Voxels.Cell(cell), "without the block: " + at);
                    }
                }
            }
            finally
            {
                Directory.Delete(options.Root + "-loaded", recursive: true);
            }
        });

        void Edit(HostedWorld world)
        {
            for (int i = 0; i < cases.Count; i++)
            {
                for (int stored = 0; stored < 4; stored++)
                {
                    foreach (int edit in cases[i]) edits[edit].Do(world.Voxels, CellOf(i, stored));
                }
            }
        }

        static void CopyFolder(string from, string to)
        {
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file) == "world.lock") continue;
                string target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }

    /// <summary>
    /// A direct edit waits for its region. It must change only the layer it was made to: a block is not terrain, and neither
    /// takes what is stored in the other.
    /// </summary>
    [Test]
    public static void AWaitingEditKeepsTheLayersApart()
    {
        var stone = new BlockStateId(1);
        var solid = new MaterialId(1);
        foreach (bool stored in new[] { false, true })
        {
            WithRoot(options =>
            {
                Int3 onlyBlock = Cell, onlySpan = Cell + new Int3(1, 0, 0), both = Cell + new Int3(2, 0, 0), undone = Cell + new Int3(3, 0, 0);
                if (stored)
                {
                    using var before = new HostedWorld(options);
                    before.SetSpan(onlyBlock, solid, default);
                    before.SetBlock(onlySpan, stone);
                    before.SetSpan(undone, solid, default);
                }

                using (var world = new HostedWorld(options))
                {
                    world.Voxels.SetBlock(onlyBlock, stone);
                    world.Voxels.SetSpan(onlySpan, solid, default);
                    world.Voxels.SetBlock(both, stone);
                    world.Voxels.SetSpan(both, solid, default);
                    world.Voxels.SetBlock(undone, stone);
                    world.Voxels.SetBlock(undone, default);
                    Assert.True(world.EnsureLoaded(Cell));
                    Check(world, "after the load");
                }

                using var reopened = new HostedWorld(options);
                reopened.EnsureLoaded(Cell);
                Check(reopened, "after a restart");

                void Check(HostedWorld world, string when)
                {
                    when += ", stored: " + stored;
                    CheckCell(onlyBlock, true, stored);
                    CheckCell(onlySpan, stored, true);
                    CheckCell(both, true, true);
                    CheckCell(undone, false, stored);

                    void CheckCell(Int3 cell, bool block, bool terrain)
                    {
                        string at = when + ", x " + cell.X;
                        Assert.Equal(block, !world.Voxels.Cell(cell).Block.IsNone, "block " + at);
                        Assert.Equal(terrain, Array.Exists(world.Voxels.ColumnSpans(cell.X, cell.Z),
                            s => s.Bottom <= cell.Y && cell.Y < s.Top && !s.Material.IsAir), "terrain " + at);
                    }
                }
            });
        }
    }

    [Test]
    public static void FailedSaveCountsAndDisposeReleasesTheLock()
    {
        WithRoot(options =>
        {
            foreach (bool denied in new[] { false, true })
            {
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.0.0.", failWrites: 2, denied: denied);
                var world = new HostedWorld(options with { FileSystem = files });
                world.EnsureLoaded(Cell);
                world.Voxels.SetBlock(Cell, new BlockStateId((ushort)(world.Voxels.Cell(Cell).Block.IsNone ? 1 : 0)));
                Exception? error = null;
                try
                {
                    world.SaveAll();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    error = ex;
                }

                Assert.NotNull(error);
                Assert.Equal(denied, error is UnauthorizedAccessException);
                Assert.Equal(1, world.UnsavedRegionCount);
                world.Dispose(); // fails once more and must not throw
                Assert.Equal(2, files.FailedWrites);
                Assert.Equal(1, world.UnsavedRegionCount);
                using var reopened = new HostedWorld(options);
            }
        });
    }

    /// <summary>A region that leaves memory is written first. A failed write is retried and does not stop the tick.</summary>
    [Test]
    public static void WritebackClearsUnsavedOnceItSucceeds()
    {
        WithRoot(options =>
        {
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.0.0.", failWrites: 1, denied: true);
            using var world = new HostedWorld(options with
            {
                FileSystem = files,
                Residency = HostingEntitySaveTests.Eager(),
            });
            world.EnsureLoaded(Cell);
            world.Voxels.SetBlock(Cell, new BlockStateId(1));
            world.SetFocus([new Double3(5000, 0, 5000)]);
            for (int i = 0; i < 60 && files.FailedWrites == 0; i++) world.Tick();
            Assert.Equal(1, files.FailedWrites);
            Assert.Equal(1, world.UnsavedRegionCount);
            for (int i = 0; i < 10; i++) world.Tick();
            Assert.False(world.IsRegionResident(Region));
            Assert.Equal(0, world.UnsavedRegionCount);
            Assert.True(world.EnsureLoaded(Cell));
            Assert.Equal(1, (int)world.Voxels.Cell(Cell).Block.Value);
        });
    }

    [Test]
    public static void EditedRegionStaysActive()
    {
        WithRoot(options =>
        {
            using var world = new HostedWorld(options);
            world.SetFocus([Cell.ToDouble3()]);
            for (int i = 0; i < 10; i++) world.Tick();
            world.Voxels.SetBlock(Cell, new BlockStateId(1));
            for (int i = 0; i < 10; i++) world.Tick();
            var regions = new List<RegionPos>();
            world.CopyActiveRegions(regions);
            Assert.True(regions.Contains(Region), "an edit froze its region");
            world.CopyResidentRegions(regions);
            Assert.True(regions.Contains(Region));
        });
    }

    [Test]
    public static void FluidOutsideTheSimulatorFillsItsCell()
    {
        WithRoot(options =>
        {
            var materials = new MaterialRegistry();
            MaterialId water = materials.RegisterMaterial("water", MaterialFlags.Fluid);
            using var world = new HostedWorld(options with { Materials = materials });
            world.EnsureLoaded(Cell);
            world.Voxels.SetSpan(Cell, default, water);
            Assert.True(world.Fluids.Sample(new Double3(1.5, 5.5, 1.5), out FluidSample sample));
            Assert.Equal(6.0, sample.SurfaceY);
            Assert.Equal(1000.0, sample.Density);
            Assert.False(world.Fluids.Sample(new Double3(1.5, 6.5, 1.5), out _));
        });
    }

    /// <summary>A server without components and a local world without codecs store the same thing.</summary>
    [Test]
    public static void AnEmptyCodecRegistryHasTheIdentityOfNoCodecs()
    {
        WithRoot(options =>
        {
            var empty = new ComponentCodecRegistry();
            using (var world = new HostedWorld(options with { Codecs = empty }))
            {
                empty.Freeze();
                world.CompleteIdentity();
            }

            using (var world = new HostedWorld(options with { Codecs = null }))
            {
                Assert.False(world.IdentityPending);
            }

            using (new HostedWorld(options)) { } // has codecs
        });
    }

    private static void WithRoot(Action<HostedWorldOptions> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-unsaved-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(HostingPersistenceTests.OptionsForRoot(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
