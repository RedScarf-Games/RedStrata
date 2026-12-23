using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Simulation;
using RedStrata.Storage;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Regions;
using RedStrata.World.Serialization;

namespace RedStrata.Hosting.Tests;

/// <summary>Entities in regions without edited blocks: every change reaches the disk, whatever happens to the region files.</summary>
public static class HostingEntitySaveTests
{
    private struct Place
    {
        public int X;
        public int Health;
    }

    /// <summary>A codec value that makes the read throw.</summary>
    private const int Poison = -1;

    /// <summary>A codec value that makes the write throw.</summary>
    private const int Unwritable = -2;

    /// <summary>A codec value that makes the read throw something that is not about the data format.</summary>
    private const int Unknown = -3;

    private static readonly RegionPos A = new(0, 0);
    private static readonly RegionPos B = new(1, 0);
    private const int InA = 10;
    private const int InB = 200;
    private const int FarAway = 1000;

    [Test]
    public static void RemovingTheLastEntityOfARegionIsSaved()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            using (var world = new HostedWorld(options))
            {
                world.Entities.Destroy(Load(world, InA));
                world.SaveAll();
                Assert.Equal(1, world.LastSaveStagedRegionCount);
                world.SaveAll();
                Assert.Equal(0, world.LastSaveStagedRegionCount, "nothing changed since");
            }

            AssertAbsent(options, InA);
        });
    }

    /// <summary>A fluid rule that is region data as well, and notes how many entities there are at each call.</summary>
    private sealed class Both : IFluidRule, IRegionData
    {
        public readonly List<string> Calls = new();
        private HostedWorld? _world;

        public FluidLevelMap Levels { get; } = new();
        public string Key => "test:both";
        public ushort Version => 1;
        public int MaxBytes => 8;

        public void Attach(HostedWorld world)
        {
            _world = world;
            world.RegionLoaded += r => Note("game loaded", r);
            world.RegionUnloaded += r => Note("game unloaded", r);
        }

        private void Note(string call, RegionPos region)
        {
            if (region == A) Calls.Add(call + " " + (_world!.Entities.TryGetByPersistentId(1, out _) ? 1 : 0));
        }

        public void Unload(RegionPos region) => Note("data unloaded", region);
        public void Read(RegionPos region, ushort version, ReadOnlySpan<byte> data) => Note("data read", region);

        public bool Write(RegionPos region, ByteWriter output)
        {
            output.WriteU8(1);
            return true;
        }

        public void CellsEdited(Int3 bottom, int count) { }
        public void RegionLoaded(RegionPos region, IReadOnlyList<StoredFluid> stored) => Note("fluid loaded", region);
        public void RegionStarted(RegionPos region) { }
        public void RegionUnloaded(RegionPos region) => Note("fluid unloaded", region);
        public void Tick(ulong tick, int budget) => Note("tick", A);
    }

    [Test]
    public static void AFluidRuleFindsTheEntitiesOfItsRegion()
    {
        WithRoot((_, options) =>
        {
            var both = new Both();
            options = options with { FluidRule = _ => both, RegionData = [both] };
            Store(options, InA);
            both.Calls.Clear();
            using var world = new HostedWorld(options with { Residency = Eager(), BlockOnWrites = true });
            Load(world, InA);
            Assert.SequenceEqual(new[] { "data read 1", "fluid loaded 1", "game loaded 1" }, both.Calls.Take(3).ToArray());
            world.SetFocus([new Double3(FarAway * 4, 5, 0)]);
            for (int i = 0; i < 400 && world.IsRegionResident(A); i++) world.Tick();
            Assert.SequenceEqual(new[] { "data unloaded 1", "fluid unloaded 1", "game unloaded 0" }, both.Calls.Where(c => c.Contains("unloaded", StringComparison.Ordinal)).ToArray());
        });
    }

    [Test]
    public static void MovingTheLastEntityOutOfARegionLeavesNoCopy()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            using (var world = new HostedWorld(options))
            {
                world.Entities.Get<Place>(Load(world, InA)).X = FarAway;
                world.SaveAll();
            }

            AssertAbsent(options, InA);
            using var reopened = new HostedWorld(options);
            Load(reopened, FarAway);
        });
    }

    /// <summary>The first save fails, so the removal must still be there for the second one.</summary>
    [Test]
    public static void ARemovalSurvivesAFailedSave()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.0.0.", failWrites: 1);
            using (var world = new HostedWorld(options with { FileSystem = files }))
            {
                world.Entities.Destroy(Load(world, InA));
                // Without entities the region file is retired, which writes no region payload. A block makes it a write.
                world.Voxels.SetBlock(new Int3(InA, 5, 0), new BlockStateId(1));
                Assert.Throws<IOException>(world.SaveAll);
                Assert.Equal(1, world.UnsavedRegionCount, world.SaveProblem);
                world.SaveAll();
                Assert.Equal(0, world.UnsavedRegionCount);
            }

            AssertAbsent(options, InA);
        });
    }

    /// <summary>
    /// A damaged file is never written, so an entity that walked there is kept in a neighbouring region, and goes home
    /// once the file is restored.
    /// </summary>
    [Test]
    public static void AnEntityInADamagedRegionIsKept()
    {
        foreach (bool knownBefore in new[] { true, false })
        {
            WithRoot((root, options) =>
            {
                Store(options, InA);
                using (var world = new HostedWorld(options))
                {
                    world.EnsureLoaded(new Int3(InB, 5, 0));
                    world.Voxels.SetBlock(new Int3(InB, 5, 0), new BlockStateId(1));
                }

                (string damaged, byte[] intact) = Damage(root, B);
                byte[] bytes = File.ReadAllBytes(damaged);
                using (var world = new HostedWorld(options))
                {
                    if (knownBefore) Assert.False(world.EnsureRegionLoaded(B));
                    world.Entities.Get<Place>(Load(world, InA)).X = InB;
                    world.SaveAll();
                    Assert.True(world.Quarantined.Contains(B));
                }

                for (int session = 0; session < 2; session++)
                {
                    using var world = new HostedWorld(options);
                    LoadNeighbourhood(world);
                    Assert.True(world.Entities.TryGetByPersistentId(1, out Entity kept), "lost, known before: " + knownBefore);
                    Assert.Equal(InB, world.Entities.Get<Place>(kept).X);
                }

                Assert.SequenceEqual(bytes, File.ReadAllBytes(damaged));
                File.WriteAllBytes(damaged, intact);
                using (var world = new HostedWorld(options)) LoadNeighbourhood(world);
                using var home = new HostedWorld(options);
                Load(home, InB);
                Assert.Equal(1, (int)home.Voxels.Cell(new Int3(InB, 5, 0)).Block.Value);
            });
        }
    }

    /// <summary>A region whose entities cannot be decoded is rolled back. That must not touch an entity that came from elsewhere.</summary>
    [Test]
    public static void ARegionThatFailsToDecodeKeepsVisitors()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            using (var world = new HostedWorld(options))
            {
                world.EnsureRegionLoaded(B);
                Add(world, 2, InB, 5);
                Add(world, 3, InB, Poison);
            }

            using (var world = new HostedWorld(options))
            {
                Entity visitor = Load(world, InA);
                world.Entities.Get<Place>(visitor).X = InB;
                Assert.False(world.EnsureRegionLoaded(B));
                Assert.True(world.Entities.IsAlive(visitor), "the visitor was removed");
                Assert.False(world.Entities.TryGetByPersistentId(2, out _), "half of the damaged region stayed");
            }

            using var reopened = new HostedWorld(options);
            LoadNeighbourhood(reopened);
            Assert.True(reopened.Entities.TryGetByPersistentId(1, out _));
        });
    }

    /// <summary>Nothing reports a changed component, so a region with entities is written when it leaves memory.</summary>
    [Test]
    public static void AChangedEntityOutlivesItsRegionInMemory()
    {
        foreach (int failures in new[] { 0, 3 })
        {
            WithRoot((root, options) =>
            {
                Store(options, InA);
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.0.0.", failWrites: failures);
                using var world = new HostedWorld(options with
                {
                    FileSystem = files,
                    Residency = Eager(),
                });
                for (int health = 1; health <= 3; health++)
                {
                    world.Entities.Get<Place>(Load(world, InA)).Health = health;
                    world.SetFocus([new Double3(5000, 0, 5000)]);
                    for (int i = 0; i < 60 && world.Entities.TryGetByPersistentId(1, out _); i++) world.Tick();
                    Assert.False(world.Entities.TryGetByPersistentId(1, out _), "the region never left");
                    Assert.False(world.IsRegionResident(A));
                    Assert.Equal(health, world.Entities.Get<Place>(Load(world, InA)).Health);
                }

                Assert.Equal(failures, files.FailedWrites);
            });
        }
    }

    /// <summary>The region is wanted again while its write keeps failing: memory is newer than the file.</summary>
    [Test]
    public static void ARegionThatReturnsBeforeItsWriteKeepsTheNewState()
    {
        WithRoot((root, options) =>
        {
            using (var first = new HostedWorld(options))
            {
                first.EnsureRegionLoaded(A);
                Add(first, 1, InA, 0);
                Add(first, 2, InA, 0);
            }

            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.0.0.", failWrites: 1000);
            var world = new HostedWorld(options with
            {
                FileSystem = files,
                Residency = Eager(),
            });
            world.Entities.Get<Place>(Load(world, InA)).Health = 7;
            Assert.True(world.Entities.TryGetByPersistentId(2, out Entity removed));
            world.Entities.Destroy(removed);
            world.SetFocus([new Double3(5000, 0, 5000)]);
            for (int i = 0; i < 60 && files.FailedWrites == 0; i++) world.Tick();
            Assert.True(files.FailedWrites > 0);
            Assert.False(world.IsRegionResident(A));
            Assert.Equal(7, world.Entities.Get<Place>(Load(world, InA)).Health);
            Assert.True(world.IsRegionResident(A));
            Assert.False(world.Entities.TryGetByPersistentId(2, out _), "the old file was read over newer memory");
            world.Dispose();
        });
    }

    /// <summary>Hosts used to store the hash of an empty registry. Those worlds still open.</summary>
    [Test]
    public static void AnOldWorldWithAnEmptyRegistryOpens()
    {
        WithRoot((root, options) =>
        {
            var empty = new ComponentCodecRegistry();
            empty.Freeze();
            using (WorldDirectory directory = WorldDirectory.Open(new PhysicalFileSystem(), root))
            {
                using var w = new ByteWriter();
                w.WriteU64(options.Seed);
                w.WriteString(options.Generator.Key.Name);
                w.WriteI32(options.Generator.Key.Version);
                w.WriteI32(options.Layout.MinY);
                w.WriteI32(options.Layout.MaxY);
                w.WriteU64(empty.SchemaHash);
                var snapshot = new WorldSnapshot();
                snapshot.SetGlobal("hosting_identity", w.ToArray());
                directory.Commit(snapshot).GetAwaiter().GetResult();
            }

            FormatWorld.MakeOld(root);
            Assert.Throws<WorldMismatchException>(() => new HostedWorld(options)); // has codecs
            using (new HostedWorld(options with { Codecs = null })) { }
            using (new HostedWorld(options)) { } // the new format lets them change
        });
    }

    /// <summary>An entity walks into a region that is not loaded while its old region leaves memory. No moment may leave it unstored.</summary>
    [Test]
    public static void AMovedEntityIsStoredBeforeItsOldRegionForgetsIt()
    {
        foreach (bool unreadable in new[] { false, true })
        {
            WithRoot((root, options) =>
            {
                Store(options, InA);
                using (var world = new HostedWorld(options))
                {
                    world.EnsureRegionLoaded(B);
                    world.Voxels.SetBlock(new Int3(InB, 5, 0), new BlockStateId(1));
                }

                string crashed = root + "-crashed";
                try
                {
                    var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.1.0.", failReads: unreadable ? int.MaxValue : 0);
                    using (var world = new HostedWorld(options with { FileSystem = files, Residency = Eager() }))
                    {
                        world.Entities.Get<Place>(Load(world, InA)).X = InB;
                        world.SetFocus([new Double3(5000, 0, 5000)]);
                        for (int i = 0; i < 40; i++)
                        {
                            world.Tick();
                            CopyDirectory(root, crashed);
                            using var copy = new HostedWorld(options with { Root = crashed });
                            LoadNeighbourhood(copy);
                            Assert.True(copy.Entities.TryGetByPersistentId(1, out _), "a crash after tick " + i + " loses the entity");
                        }

                        world.SaveAll();
                        Assert.Equal(unreadable, world.UnsavedRegionCount > 0);
                    }

                    using var reopened = new HostedWorld(options);
                    LoadNeighbourhood(reopened);
                    Assert.True(reopened.Entities.TryGetByPersistentId(1, out Entity entity));
                    Assert.Equal(unreadable ? InA : InB, reopened.Entities.Get<Place>(entity).X);
                }
                finally
                {
                    if (Directory.Exists(crashed)) Directory.Delete(crashed, recursive: true);
                }
            });
        }
    }

    /// <summary>The focus jumps on before its regions are attached. They must leave memory, with their changes written.</summary>
    [Test]
    public static void CancelledLoadsLeaveMemory()
    {
        WithRoot((root, options) =>
        {
            using (var world = new HostedWorld(options))
            {
                for (int i = 0; i < 10; i++)
                {
                    world.EnsureLoaded(new Int3(i * FarAway, 5, 0));
                    world.Voxels.SetBlock(new Int3(i * FarAway, 5, 0), new BlockStateId(1));
                    Add(world, (ulong)i + 1, i * FarAway, 0);
                }
            }

            using (var world = new HostedWorld(options with { Residency = Eager() }))
            {
                for (int i = 0; i < 10; i++)
                {
                    world.SetFocus([new Double3(i * FarAway, 5, 0)]);
                    world.Tick();
                    if (i == 3 && world.Entities.TryGetByPersistentId(4, out Entity entity)) world.Entities.Destroy(entity);
                }

                world.SetFocus([new Double3(-90000, 5, 0)]);
                for (int i = 0; i < 60; i++) world.Tick();
                var chunks = new List<ChunkPos>();
                world.Voxels.CopyChunkPositions(chunks);
                Assert.Equal(0, chunks.Count);
                for (ulong id = 1; id <= 10; id++) Assert.False(world.Entities.TryGetByPersistentId(id, out _), "entity " + id + " stayed");
            }

            using var reopened = new HostedWorld(options);
            for (int i = 0; i < 10; i++)
            {
                reopened.EnsureLoaded(new Int3(i * FarAway, 5, 0));
                Assert.Equal(i != 3, reopened.Entities.TryGetByPersistentId((ulong)i + 1, out _), "entity " + (i + 1));
                Assert.Equal(1, (int)reopened.Voxels.Cell(new Int3(i * FarAway, 5, 0)).Block.Value);
            }
        });
    }

    /// <summary>
    /// The new region of an entity is written and leaves memory while its old one stays. After a crash neither file may hold
    /// the old state, or it would win when its region is loaded first.
    /// </summary>
    [Test]
    public static void AMovedEntityLeavesNoOldCopyBehind()
    {
        WithRoot((root, options) =>
        {
            string crashed = root + "-crashed";
            try
            {
                using (var world = new HostedWorld(options with { Residency = Eager() }))
                {
                    world.SetFocus([new Double3(InA, 5, 0)]);
                    world.EnsureLoaded(new Int3(InA, 5, 0));
                    world.EnsureLoaded(new Int3(FarAway, 5, 0));
                    Entity entity = Add(world, 1, InA, 100);
                    world.SaveAll();
                    world.Entities.Get<Place>(entity) = new Place { X = FarAway, Health = 7 };
                    for (int i = 0; i < 40; i++) world.Tick();
                    Assert.True(world.IsRegionResident(A), "precondition: the old region stays");
                    Assert.False(world.Entities.TryGetByPersistentId(1, out _), "precondition: the new region left");
                    CopyDirectory(root, crashed);
                }

                foreach (int first in new[] { InA, FarAway })
                {
                    using var world = new HostedWorld(options with { Root = crashed });
                    world.EnsureLoaded(new Int3(first, 5, 0));
                    world.EnsureLoaded(new Int3(FarAway, 5, 0));
                    Assert.True(world.Entities.TryGetByPersistentId(1, out Entity entity));
                    Place place = world.Entities.Get<Place>(entity);
                    Assert.Equal((FarAway, 7), (place.X, place.Health), "loaded first: " + first);
                }
            }
            finally
            {
                if (Directory.Exists(crashed)) Directory.Delete(crashed, recursive: true);
            }
        });
    }

    /// <summary>An entity that the game cannot encode holds back its own region, in the tick, in a save and in Dispose.</summary>
    [Test]
    public static void AnUnwritableEntityHoldsBackOnlyItsRegion()
    {
        foreach (bool leave in new[] { false, true })
        {
            WithRoot((root, options) =>
            {
                Store(options, InA);
                var log = new Lines();
                var other = new Int3(FarAway, 5, 0);
                using (var world = new HostedWorld(options with { Residency = Eager(), Logger = new Logger(log, "test") }))
                {
                    Entity broken = Load(world, InA);
                    world.Voxels.SetBlock(new Int3(InA, 6, 0), new BlockStateId(1));
                    world.Entities.Get<Place>(broken).Health = Unwritable;
                    world.EnsureLoaded(other);
                    world.Voxels.SetBlock(other, new BlockStateId(1));
                    if (leave)
                    {
                        world.SetFocus([new Double3(90000, 5, 0)]);
                        for (int i = 0; i < 300; i++) world.Tick();
                        Assert.False(world.IsRegionResident(WorldLayout.RegionOfCell(FarAway, 0)), "the other region is stuck");
                    }

                    world.SaveAll();
                    Assert.Equal(1, world.UnsavedRegionCount, world.SaveProblem);
                    Assert.True(world.IsRegionResident(A) && world.Entities.IsAlive(broken));
                    world.SaveAll();
                    Assert.Equal(1, log.Count("cannot be encoded, so"));
                    Assert.True(world.SaveProblem!.Contains("cannot be encoded"), world.SaveProblem);
                }

                using (var reopened = new HostedWorld(options))
                {
                    reopened.EnsureLoaded(other);
                    Assert.Equal(1, (int)reopened.Voxels.Cell(other).Block.Value);
                    Assert.Equal(0, reopened.Entities.Get<Place>(Load(reopened, InA)).Health, "the stored state stays");
                }
            });
        }
    }

    /// <summary>
    /// Whatever the game's codec throws while it reads, or bytes behind the last entity, makes that region damaged and nothing
    /// else: no entity of it stays, ticks go on, and the final save writes the other regions.
    /// </summary>
    [Test]
    public static void AnyErrorWhileReadingEntitiesCostsOnlyThatRegion()
    {
        foreach (bool trailing in new[] { false, true })
        {
            WithRoot((root, options) =>
            {
                Store(options, InA);
                using (var world = new HostedWorld(options))
                {
                    Load(world, InA);
                    Add(world, 2, InA, trailing ? 0 : Unknown);
                }

                if (trailing) AppendToEntities(root, A);
                string file = RegionFiles.Current(root, A);
                byte[] stored = File.ReadAllBytes(file);
                var other = new Int3(InB, 5, 0);
                var log = new Lines();
                using (var world = new HostedWorld(options with { Logger = new Logger(log, "test") }))
                {
                    world.EnsureLoaded(other);
                    world.Voxels.SetBlock(other, new BlockStateId(1));
                    world.Voxels.SetBlock(new Int3(InA, 5, 0), new BlockStateId(1)); // makes the save load the region
                    world.SaveAll();
                    world.SetFocus([new Double3(InA, 5, 0)]);
                    for (int i = 0; i < 5; i++) world.Tick();
                    Assert.True(world.Quarantined.Contains(A));
                    Assert.Equal(0, world.Entities.EntityCount, "an entity of the damaged region stays");
                    if (!trailing) Assert.Equal(1, log.Count("no such item"));
                }

                Assert.SequenceEqual(stored, File.ReadAllBytes(file));
                using var reopened = new HostedWorld(options);
                reopened.EnsureLoaded(other);
                Assert.Equal(1, (int)reopened.Voxels.Cell(other).Block.Value);
            });
        }
    }

    private static void AppendToEntities(string root, RegionPos pos)
    {
        using WorldDirectory directory = WorldDirectory.Open(new PhysicalFileSystem(), root);
        Assert.Equal(RegionReadStatus.Ok, directory.ReadRegion(pos, out byte[]? payload));
        var writer = new SectionWriter();
        foreach (Section section in SectionReader.Parse(payload!))
        {
            writer.Add(section.Id, section.Version, section.Id == WorldPersistence.EntitiesSectionId ? [.. section.Payload, 0] : section.Payload);
        }

        var snapshot = new WorldSnapshot();
        snapshot.SetRegion(pos, writer.Build());
        directory.Commit(snapshot).GetAwaiter().GetResult();
    }

    /// <summary>The entity that could not be encoded is gone or walked away. Then nothing is lost and nothing may say so.</summary>
    [Test]
    public static void ARegionWithoutItsBrokenEntityIsSaved()
    {
        foreach (bool stored in new[] { false, true })
        {
            foreach (bool walk in new[] { false, true })
            {
                foreach (bool save in new[] { false, true })
                {
                    WithRoot((root, options) =>
                    {
                        string at = "stored " + stored + ", walk " + walk + ", save " + save;
                        if (stored) Store(options, InA);
                        using (var world = new HostedWorld(options with { Residency = Eager() }))
                        {
                            world.EnsureRegionLoaded(A);
                            world.EnsureRegionLoaded(B);
                            Entity entity = stored ? Load(world, InA) : Add(world, 1, InA, 0);
                            world.Entities.Get<Place>(entity).Health = Unwritable;
                            world.SaveAll();
                            Assert.Equal(1, world.UnsavedRegionCount, at);
                            if (walk) world.Entities.Get<Place>(entity) = new Place { X = InB, Health = 5 };
                            else world.Entities.Destroy(entity);
                            if (save)
                            {
                                world.SaveAll();
                            }
                            else
                            {
                                world.SetFocus([new Double3(90000, 5, 0)]);
                                for (int i = 0; i < 300; i++) world.Tick();
                                Assert.False(world.IsRegionResident(A), at);
                            }

                            Assert.Null(world.SaveProblem, at);
                            Assert.Equal(0, world.UnsavedRegionCount, at);
                        }

                        using var reopened = new HostedWorld(options);
                        reopened.EnsureRegionLoaded(A);
                        reopened.EnsureRegionLoaded(B);
                        Assert.Equal(walk, reopened.Entities.TryGetByPersistentId(1, out _), at);
                    });
                }
            }
        }
    }

    /// <summary>A region waits for the one its entity walked into, and that one is damaged. It is written soon after that is known.</summary>
    [Test]
    public static void ADamagedTargetDoesNotDelayTheRegionThatWaits()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            var target = new Int3(FarAway, 5, 0);
            RegionPos far = WorldLayout.RegionOfCell(FarAway, 0);
            using (var world = new HostedWorld(options))
            {
                world.EnsureLoaded(target);
                world.Voxels.SetBlock(target, new BlockStateId(1));
            }

            string file = RegionFiles.Current(root, far);
            byte[] bytes = File.ReadAllBytes(file);
            bytes[^1] ^= 1;
            File.WriteAllBytes(file, bytes);
            using var again = new HostedWorld(options with { Residency = Eager() });
            again.Entities.Get<Place>(Load(again, InA)).X = FarAway;
            again.SetFocus([new Double3(90000, 5, 0)]);
            for (int i = 0; i < 60; i++) // other loads would end the wait, so let them finish first
            {
                again.EnsureRegionLoaded(A);
                again.Tick();
            }

            int ticks = 0;
            while (!again.Quarantined.Contains(far) && ticks++ < 200) again.Tick();
            Assert.True(again.Quarantined.Contains(far), "precondition: the target was requested");
            for (int i = 0; i < 10; i++) again.Tick();
            Assert.Equal(0, again.PendingWriteback, "the region still waits");
        });
    }

    [Test]
    public static void ARepairedEntityIsWrittenAgain()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            using (var world = new HostedWorld(options with { Residency = Eager() }))
            {
                Entity entity = Load(world, InA);
                world.Entities.Get<Place>(entity).Health = Unwritable;
                world.SetFocus([new Double3(90000, 5, 0)]);
                for (int i = 0; i < 100; i++) world.Tick();
                world.Entities.Get<Place>(entity).Health = 5;
                for (int i = 0; i < 200; i++) world.Tick();
                Assert.False(world.IsRegionResident(A));
                Assert.Equal(0, world.UnsavedRegionCount);
                Assert.Null(world.SaveProblem);
            }

            using var reopened = new HostedWorld(options);
            Assert.Equal(5, reopened.Entities.Get<Place>(Load(reopened, InA)).Health);
        });
    }

    /// <summary>The game cannot tell where an entity is. That entity is not saved and its stored state stays; the rest is saved.</summary>
    [Test]
    public static void AnEntityWithoutARegionHoldsBackOnlyItself()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            Func<EntityWorld, Entity, RegionPos> regionOf = options.RegionOf!;
            var log = new Lines();
            using (var world = new HostedWorld(options with
            {
                Logger = new Logger(log, "test"),
                RegionOf = (w, e) => w.Get<Place>(e).Health == Unwritable ? throw new InvalidOperationException("no place") : regionOf(w, e),
            }))
            {
                world.Entities.Get<Place>(Load(world, InA)).Health = Unwritable;
                world.EnsureLoaded(new Int3(InB, 5, 0));
                Add(world, 2, InB, 3);
                world.SaveAll();
                Assert.True(world.UnsavedRegionCount > 0);
                Assert.Equal(1, log.Count("no place"));
            }

            using var reopened = new HostedWorld(options);
            LoadNeighbourhood(reopened);
            Assert.True(reopened.Entities.TryGetByPersistentId(1, out _));
            Assert.True(reopened.Entities.TryGetByPersistentId(2, out Entity other));
            Assert.Equal(3, reopened.Entities.Get<Place>(other).Health);
        });
    }

    /// <summary>A region that cannot be read holds back the regions whose entities walked into it, and no others.</summary>
    [Test]
    public static void AnUnreadableRegionHoldsBackOnlyWhatDependsOnIt()
    {
        WithRoot((root, options) =>
        {
            Store(options, InA);
            using (var world = new HostedWorld(options))
            {
                world.EnsureRegionLoaded(B);
                world.Voxels.SetBlock(new Int3(InB, 5, 0), new BlockStateId(1));
            }

            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.1.0.", failReads: int.MaxValue);
            using (var world = new HostedWorld(options with { FileSystem = files }))
            {
                world.Entities.Get<Place>(Load(world, InA)).X = InB;
                for (int i = 5; i < 10; i++) world.SetBlock(new Int3(i * WorldLayout.RegionCells, 5, 0), new BlockStateId(1));
                world.SaveAll();
                Assert.Equal(5, world.LastSaveStagedRegionCount);
                Assert.Equal(2, world.UnsavedRegionCount, "the unreadable region and the one that the entity left");
                Assert.True(world.SaveProblem!.StartsWith("1 region cannot be read"), world.SaveProblem);
            }

            using var reopened = new HostedWorld(options);
            LoadNeighbourhood(reopened);
            Assert.True(reopened.Entities.TryGetByPersistentId(1, out _), "the entity is lost");
            for (int i = 5; i < 10; i++)
            {
                var cell = new Int3(i * WorldLayout.RegionCells, 5, 0);
                reopened.EnsureLoaded(cell);
                Assert.Equal(1, (int)reopened.Voxels.Cell(cell).Block.Value, "edit at " + cell);
            }
        });
    }

    private sealed class Lines : ILogSink
    {
        private readonly List<string> _lines = [];

        public void Write(LogLevel level, string category, string message, Exception? error) => _lines.Add(message + " " + error?.Message);

        public int Count(string text) => _lines.FindAll(line => line.Contains(text, StringComparison.Ordinal)).Count;
    }

    /// <summary>
    /// Random edits, water, walks, removals, players at region borders, saves and a failing disk over regions that keep
    /// leaving memory when they are idle, compared with a simple model during play, after each reopening and after crashes.
    /// </summary>
    [Test]
    public static void RandomPlayMatchesAModel() => PlayRandomly(0, 10);

    [Test(Category = "slow")]
    public static void LongRandomPlayMatchesAModel() => PlayRandomly(10, 400);

    private static void PlayRandomly(int firstSeed, int count)
    {
        int unloaded = 0;
        for (int i = 0; i < count; i++)
        {
            int seed = firstSeed + i;
            WithRoot((root, options) => unloaded += PlayRandomly(root, options, seed));
        }

        Assert.True(unloaded > 10 * count, "only " + unloaded + " regions left memory, so little was tested");
    }

    /// <returns>Number of times a region left memory.</returns>
    private static int PlayRandomly(string root, HostedWorldOptions options, int seed)
    {
        const int regions = 10;
        var materials = new MaterialRegistry();
        MaterialId stone = materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        MaterialId water = materials.RegisterMaterial("test:water", MaterialFlags.Fluid);
        materials.RegisterBlockState("test:stone", stone);
        materials.Freeze();
        // Every second seed runs its writes beside the ticks, as a game does. Such a seed does not repeat step by step.
        options = options with { Materials = materials, BlockOnWrites = seed % 2 == 0 };
        var random = new Random(seed);
        var places = new SortedDictionary<ulong, int>();
        var blocks = new HashSet<Int3>();
        var still = new HashSet<Int3>();
        var sources = new HashSet<Int3>();
        var history = new PlayHistory();
        ulong lastId = 0;
        int unloaded = 0;
        int RandomX() => random.Next(regions * WorldLayout.RegionCells);

        // Every second place is at a border, where an edit, a walker or a player needs two regions.
        int BorderX() => random.Next(2) == 0 ? RandomX()
            : Math.Clamp((random.Next(regions + 1) * WorldLayout.RegionCells) + random.Next(-2, 2), 2, (regions * WorldLayout.RegionCells) - 3);

        for (int session = 0; session < 3; session++)
        {
            string at = "seed " + seed + ", session " + session;
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.");
            using (var world = new HostedWorld(options with { FileSystem = files, Residency = Eager(random.Next(2, 8)) }))
            {
                world.RegionUnloaded += _ => unloaded++;
                for (int step = 0; step < 80; step++)
                {
                    int x = BorderX();
                    switch (random.Next(15))
                    {
                        case 0:
                            world.EnsureLoaded(new Int3(x, 5, 0));
                            Add(world, ++lastId, x, 0);
                            places[lastId] = x;
                            history.Put(lastId, x);
                            break;
                        case 1:
                            foreach (ulong id in new List<ulong>(places.Keys))
                            {
                                if (random.Next(4) != 0 || !world.Entities.TryGetByPersistentId(id, out Entity gone)) continue;
                                world.Entities.Destroy(gone);
                                places.Remove(id);
                            }

                            break;
                        case 2 or 3:
                            foreach (ulong id in new List<ulong>(places.Keys))
                            {
                                if (random.Next(2) != 0 || !world.Entities.TryGetByPersistentId(id, out Entity walker)) continue;
                                places[id] = BorderX();
                                world.Entities.Get<Place>(walker) = new Place { X = places[id], Health = history.Put(id, places[id]) };
                            }

                            break;
                        case 4:
                            var cell = new Int3(x, 5, 0);
                            world.Voxels.SetBlock(cell, new BlockStateId(1));
                            blocks.Add(cell);
                            break;
                        case 5:
                            files.FailWrites(random.Next(4));
                            break;
                        case 6:
                            if (random.Next(2) == 0)
                            {
                                world.BeginSave(random.Next(4) == 0 ? SaveMode.Full : SaveMode.Incremental);
                                break;
                            }

                            try
                            {
                                world.SaveAll();
                                if (world.UnsavedRegionCount == 0) history.Saved(places.Keys, lastId);
                            }
                            catch (IOException)
                            {
                                Assert.True(world.UnsavedRegionCount > 0, at);
                            }

                            break;
                        case 7:
                            world.SetFocus([new Double3(x, 5, 0)]);
                            break;
                        case 8:
                            world.SetFocus([new Double3(x, 5, 0), new Double3(BorderX(), 5, 0)]);
                            break;
                        case 9:
                            var pond = new Int3(x, 8, 0);
                            world.Voxels.SetSpan(pond, MaterialId.Air, water);
                            still.Add(pond);
                            break;
                        case 12:
                            lock (files.Gate) AssertCrash(root, options, regions, history, places, at + ", step " + step);
                            break;
                        case 10:
                            files.FailReads(random.Next(3));
                            break;
                        case 11:
                            // A source in a stone basin, whose walls may stand in the next region.
                            var source = new Int3(x & ~1, 11, 0);
                            if (!world.EnsureLoaded(source)) break;
                            foreach (Int3 wall in new Int3[] { new(-1, 0, 0), new(1, 0, 0), new(0, 0, -1), new(0, 0, 1), new(0, -1, 0) })
                            {
                                world.Voxels.SetSpan(source + wall, stone, MaterialId.Air);
                            }

                            world.FluidSimulator.AddSource(source, water);
                            sources.Add(source);
                            still.Add(source);
                            break;
                        default:
                            for (int i = random.Next(1, 6); i > 0; i--) world.Tick();
                            break;
                    }

                    for (ulong id = 1; id <= lastId; id++)
                    {
                        if (!world.Entities.TryGetByPersistentId(id, out Entity live)) continue;
                        Assert.True(places.TryGetValue(id, out int expected), at + ", step " + step + ": entity " + id + " came back");
                        Assert.Equal(expected, world.Entities.Get<Place>(live).X, at + ", step " + step + ": entity " + id);
                    }

                    foreach (Int3 cell in blocks)
                    {
                        if (!world.IsRegionResident(WorldLayout.RegionOfCell(cell.X, cell.Z))) continue;
                        Assert.Equal(1, (int)world.Voxels.Cell(cell).Block.Value, at + ", step " + step + ": block " + cell);
                    }

                    foreach (Int3 cell in still)
                    {
                        if (!world.IsRegionResident(WorldLayout.RegionOfCell(cell.X, cell.Z))) continue;
                        Assert.Equal(water, world.Voxels.Cell(cell).Fluid, at + ", step " + step + ": water " + cell);
                    }

                    foreach (Int3 cell in sources)
                    {
                        if (!world.IsRegionResident(WorldLayout.RegionOfCell(cell.X, cell.Z))) continue;
                        Assert.True(world.FluidSimulator.Levels.TryGet(FluidCells.Key(cell), out FluidEntry entry)
                            && entry.Level == FluidLevelMap.SourceLevel, at + ", step " + step + ": level at " + cell);
                    }
                }

                files.FailReads(0);
                files.FailWrites(0);
                world.SaveAll();
                Assert.Equal(0, world.UnsavedRegionCount, at);
                history.Saved(places.Keys, lastId);
                int leaving = world.PendingWriteback; // may be unloaded and loaded again by the save, which then writes them once more
                world.SaveAll();
                Assert.True(world.LastSaveStagedRegionCount <= leaving, at + ": nothing changed since");
            }

            using var reopened = new HostedWorld(options);
            for (int region = 0; region < regions; region++) reopened.EnsureRegionLoaded(new RegionPos(region, 0));
            for (ulong id = 1; id <= lastId; id++)
            {
                bool stored = reopened.Entities.TryGetByPersistentId(id, out Entity entity);
                Assert.Equal(places.ContainsKey(id), stored, at + ": entity " + id + " after reopening");
                if (stored) Assert.Equal(places[id], reopened.Entities.Get<Place>(entity).X, at + ": entity " + id);
            }

            foreach (Int3 cell in blocks) Assert.Equal(1, (int)reopened.Voxels.Cell(cell).Block.Value, at + ": block " + cell);
            foreach (Int3 cell in still) Assert.Equal(water, reopened.Voxels.Cell(cell).Fluid, at + ": water " + cell);
            foreach (Int3 cell in sources)
            {
                Assert.True(reopened.FluidSimulator.Levels.TryGet(FluidCells.Key(cell), out FluidEntry level) && level.Level == FluidLevelMap.SourceLevel,
                    at + ": level " + cell);
            }
        }

        return unloaded;
    }

    /// <summary>Every state an entity had, and the state of all of them in the last complete save.</summary>
    private sealed class PlayHistory
    {
        private readonly Dictionary<ulong, List<int>> _places = new();
        private readonly Dictionary<ulong, int> _saved = new();
        private ulong _lastSavedId;

        /// <summary>Records where the entity is now. The result is its version, kept as its health.</summary>
        public int Put(ulong id, int x)
        {
            if (!_places.TryGetValue(id, out List<int>? all)) _places.Add(id, all = []);
            all.Add(x);
            return all.Count - 1;
        }

        public void Saved(IEnumerable<ulong> alive, ulong lastId)
        {
            _saved.Clear();
            foreach (ulong id in alive) _saved.Add(id, _places[id].Count - 1);
            _lastSavedId = lastId;
        }

        /// <summary>What a crash leaves is a state that was there at or after the last save, for each entity.</summary>
        public void Check(SortedDictionary<ulong, Place> found, SortedDictionary<ulong, int> alive, string at)
        {
            foreach ((ulong id, Place place) in found)
            {
                Assert.Equal(_places[id][place.Health], place.X, at + ": entity " + id + " is a mix of two states");
                Assert.True(id > _lastSavedId || _saved.ContainsKey(id), at + ": entity " + id + " was removed before the save");
                Assert.True(place.Health >= _saved.GetValueOrDefault(id), at + ": entity " + id + " is older than the save");
            }

            foreach (ulong id in _saved.Keys)
            {
                Assert.True(found.ContainsKey(id) || !alive.ContainsKey(id), at + ": entity " + id + " is lost");
            }
        }
    }

    /// <summary>Opens a copy of the save as it is on disk now. The order in which its regions are loaded must not matter.</summary>
    private static void AssertCrash(string root, HostedWorldOptions options, int regions, PlayHistory history,
        SortedDictionary<ulong, int> alive, string at)
    {
        string crashed = root + "-crashed";
        try
        {
            CopyDirectory(root, crashed);
            SortedDictionary<ulong, Place> forward = Read(1);
            history.Check(forward, alive, at + ", crash");
            Assert.True(Same(forward, Read(1)), at + ", crash: the next save changes the entities");
            CopyDirectory(root, crashed);
            Assert.True(Same(forward, Read(-1)), at + ", crash: another order of loading gives other entities");
        }
        finally
        {
            if (Directory.Exists(crashed)) Directory.Delete(crashed, recursive: true);
        }

        SortedDictionary<ulong, Place> Read(int step)
        {
            using var world = new HostedWorld(options with { Root = crashed });
            for (int i = step > 0 ? 0 : regions - 1; i >= 0 && i < regions; i += step) world.EnsureRegionLoaded(new RegionPos(i, 0));
            var found = new SortedDictionary<ulong, Place>();
            foreach (var row in world.Entities.Query().Read<PersistentId>().Read<Place>().Build().Each<PersistentId, Place>())
            {
                found.Add(world.Entities.Get<PersistentId>(row.Entity).Value, world.Entities.Get<Place>(row.Entity));
            }

            return found;
        }

        static bool Same(SortedDictionary<ulong, Place> a, SortedDictionary<ulong, Place> b)
        {
            if (a.Count != b.Count) return false;
            foreach ((ulong id, Place place) in a)
            {
                if (!b.TryGetValue(id, out Place other) || other.X != place.X || other.Health != place.Health) return false;
            }

            return true;
        }
    }

    /// <summary>Residency that evicts a region a few ticks after the last interest in it.</summary>
    internal static RegionResidencyConfig Eager(int idleTicks = 5)
    {
        RegionResidencyConfig s = RegionResidencyConfig.Standard();
        long tick = 1_000_000_000L / new SimulationOptions().TickRate;
        return new RegionResidencyConfig(s.MaxResident, idleTicks * tick, s.MaxPinNanos, 16, 0, 0, 0, 4, 1, s.HeavyBytes, 8);
    }

    private static void CopyDirectory(string from, string to)
    {
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "world.lock") continue;
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static Entity Add(HostedWorld world, ulong id, int x, int health)
    {
        Entity entity = world.Entities.Create();
        world.Entities.Add(entity, new PersistentId(id));
        world.Entities.Add(entity, new Place { X = x, Health = health });
        return entity;
    }

    /// <summary>Saves a world that holds entity 1 at <paramref name="x"/> and no edited blocks.</summary>
    private static void Store(HostedWorldOptions options, int x)
    {
        using var world = new HostedWorld(options);
        world.EnsureLoaded(new Int3(x, 5, 0));
        Add(world, 1, x, 0);
    }

    /// <summary>Loads the region at <paramref name="x"/> and returns entity 1, which must be there.</summary>
    private static Entity Load(HostedWorld world, int x)
    {
        world.SetFocus([new Double3(x, 5, 0)]);
        Assert.True(world.EnsureLoaded(new Int3(x, 5, 0)));
        Assert.True(world.Entities.TryGetByPersistentId(1, out Entity entity), "entity 1 is not stored at " + x);
        Assert.Equal(x, world.Entities.Get<Place>(entity).X);
        return entity;
    }

    private static void AssertAbsent(HostedWorldOptions options, int x)
    {
        using var world = new HostedWorld(options);
        Assert.True(world.EnsureLoaded(new Int3(x, 5, 0)));
        Assert.False(world.Entities.TryGetByPersistentId(1, out _), "entity 1 is still stored at " + x);
    }

    private static void LoadNeighbourhood(HostedWorld world)
    {
        for (int x = -1; x <= 3; x++)
        {
            for (int z = -1; z <= 1; z++) world.EnsureRegionLoaded(new RegionPos(x, z));
        }
    }

    private static (string File, byte[] Intact) Damage(string root, RegionPos region)
    {
        string file = RegionFiles.Current(root, region);
        byte[] bytes = File.ReadAllBytes(file);
        byte[] intact = File.ReadAllBytes(file);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(file, bytes);
        return (file, intact);
    }

    private static void WithRoot(Action<string, HostedWorldOptions> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-entities-" + Guid.NewGuid().ToString("N"));
        var codecs = new ComponentCodecRegistry();
        codecs.Register(new ComponentCodec<Place>("place", 1, ComponentCodecFlags.Persistent,
            static (in Place p, ByteWriter w) =>
            {
                if (p.Health == Unwritable) throw new InvalidOperationException("the game cannot write this");
                w.WriteI32(p.X);
                w.WriteI32(p.Health);
            },
            static (ref ByteReader r, ushort _) =>
            {
                var p = new Place { X = r.ReadI32(), Health = r.ReadI32() };
                if (p.Health == Unknown) throw new KeyNotFoundException("no such item");
                return p.Health != Poison ? p : throw new WireFormatException("poison");
            }));
        codecs.Freeze();
        try
        {
            body(root, HostingPersistenceTests.OptionsForRoot(root) with
            {
                Codecs = codecs,
                RegionOf = static (w, e) => WorldLayout.RegionOfCell(w.Get<Place>(e).X, 0),
            });
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
