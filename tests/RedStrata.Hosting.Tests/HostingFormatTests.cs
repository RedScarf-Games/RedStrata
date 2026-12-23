using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Storage;
using RedStrata.Storage.Tests;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Fluids;

namespace RedStrata.Hosting.Tests;

/// <summary>Worlds of every save format ever released open, and content may change between two versions of a game.</summary>
public static class HostingFormatTests
{
    private static readonly string[] Formats = ["format1", "format2"];

    /// <summary>Writes a new fixture. Run it by hand, once, when a format is final: set RS_FIXTURE to the target folder.</summary>
    [Test(Category = "fixture")]
    public static void WriteFixture()
    {
        if (Environment.GetEnvironmentVariable("RS_FIXTURE") is { Length: > 0 } root) FormatWorld.Build(root, fills: true);
    }

    [Test]
    public static void EveryFormatOpensWithItsContent()
    {
        foreach (string format in (string[])[.. Formats, "format3"])
        {
            FormatWorld.With(format, (root, expected) =>
            {
                // The second session reads what the first one wrote.
                for (int session = 0; session < 2; session++)
                {
                    using var world = new HostedWorld(FormatWorld.Options(root));
                    FormatWorld.LoadAll(world);
                    Assert.Equal(0, world.Quarantined.Count, format);
                    Assert.SequenceEqual(expected, FormatWorld.Dump(world).ToArray());
                    Assert.True(world.TryReadPlayerRecord(FormatWorld.Player, out byte[]? record));
                    Assert.SequenceEqual(FormatWorld.PlayerRecord, record!);
                    if (format != "format1")
                    {
                        // Format 1 has no levels.
                        Assert.True(world.FluidSimulator.Levels.TryGet(FluidCells.Key(FormatWorld.Source), out FluidEntry source), format);
                        Assert.Equal(FluidLevelMap.SourceLevel, source.Level, format);
                        Assert.True(world.FluidSimulator.Levels.TryGet(FluidCells.Key(FormatWorld.Source + new Int3(1, 0, 0)), out FluidEntry next), format);
                        Assert.Equal(FluidLevelMap.SourceLevel - 1, next.Level, format);
                    }

                    world.SaveAll(SaveMode.Full);
                }
            });
        }
    }

    [Test]
    public static void ContentMayBeReorderedAddedRemovedAndReturned()
    {
        foreach (string format in Formats)
        {
            FormatWorld.With(format, (root, expected) =>
            {
                Visit(root, null, null);
                Visit(root, FormatWorld.Registry(["new:first", "fix:water", "fix:reed", "fix:grass", "fix:rock"], ["fix:flower", "new:block", "fix:lamp", "fix:brick"]), null);
                Visit(root, FormatWorld.Registry(["fix:rock"], []), "fix:grass, fix:reed, fix:water, new:first, fix:brick, fix:lamp, fix:flower, new:block");
                Visit(root, FormatWorld.Registry(["fix:rock", "fix:water"], ["fix:lamp"]), "fix:grass, fix:reed, new:first, fix:brick, fix:flower, new:block");
                Visit(root, null, "new:first, new:block");

                void Visit(string at, MaterialRegistry? materials, string? missing)
                {
                    using var world = new HostedWorld(FormatWorld.Options(at, materials));
                    Assert.Equal(missing ?? "", string.Join(", ", world.Voxels.Materials.MissingKeys()));
                    FormatWorld.LoadAll(world);
                    Assert.Equal(0, world.Quarantined.Count);
                    Assert.SequenceEqual(expected, FormatWorld.Dump(world).ToArray());
                    world.SetFocus([new Double3(20, 5, 20)]);
                    for (int i = 0; i < 40; i++) world.Tick();
                    Assert.SequenceEqual(expected, FormatWorld.Dump(world).ToArray());
                    world.SaveAll(SaveMode.Full);
                }
            });
        }
    }

    /// <summary>The same rule holds for edits that wait for a region: only digging removes what the game no longer knows.</summary>
    [Test]
    public static void APlaceholderInARegionThatIsNotLoadedIsKeptToo()
    {
        FormatWorld.With("format1", (root, expected) =>
        {
            using (new HostedWorld(FormatWorld.Options(root))) { }
            var grass = new Int3(3, 3, 1);
            var lamp = new Int3(6, 3, 1);
            var dug = new Int3(7, 3, 1);
            using (var world = new HostedWorld(FormatWorld.Options(root, FormatWorld.Registry(["fix:rock"], ["fix:brick"]))))
            {
                Assert.False(world.IsRegionResident(default));
                world.Voxels.Fill(grass, new MaterialId(1));
                world.Voxels.SetBlock(lamp, new BlockStateId(1));
                world.Voxels.Excavate(dug);
                world.Voxels.SetBlock(dug, new BlockStateId(1));
                world.EnsureRegionLoaded(default);
                Assert.True(world.Voxels.IsMissing(grass) && world.Voxels.IsMissing(lamp) && !world.Voxels.IsMissing(dug));
            }

            using var again = new HostedWorld(FormatWorld.Options(root));
            FormatWorld.LoadAll(again);
            string[] now = FormatWorld.Dump(again).ToArray();
            Assert.SequenceEqual(new[] { "7 3 1 air fix:flower air 0" }, expected.Except(now).ToArray());
            Assert.SequenceEqual(new[] { "7 3 1 air fix:brick air 0" }, now.Except(expected).ToArray());
        });
    }

    [Test]
    public static void OpeningAnUpgradedWorldWritesNothing()
    {
        FormatWorld.With("format1", (root, _) =>
        {
            using (new HostedWorld(FormatWorld.Options(root))) { }
            string[] before = Files(root);
            using (new HostedWorld(FormatWorld.Options(root, FormatWorld.Registry(["new:one", "fix:rock"], [])))) { }
            using (new HostedWorld(FormatWorld.Options(root, codecs: Codecs(2)) with { SaveVersion = 4 })) { }
            Assert.SequenceEqual(before, Files(root));
        });
    }

    [Test]
    public static void ComponentsMayComeAndGoAndGetNewVersions()
    {
        FormatWorld.With("format1", (root, _) =>
        {
            using (new HostedWorld(FormatWorld.Options(root))) { }

            // Without the tag codec, one entity walks into another region.
            var spotOnly = new ComponentCodecRegistry();
            spotOnly.Register(FormatWorld.SpotCodec());
            using (var world = new HostedWorld(FormatWorld.Options(root, codecs: spotOnly)))
            {
                FormatWorld.LoadAll(world);
                Assert.True(world.Entities.TryGetByPersistentId(11, out Entity entity));
                Assert.False(world.Entities.Has<FormatWorld.Tag>(entity));
                Assert.Equal("fix:tag", world.UnknownComponents!.Of(entity)[0].Name);
                world.Entities.Get<FormatWorld.Spot>(entity).X = 130;
                world.SaveAll();
            }

            // Without the position the game cannot tell the region, so the entity stays where it is stored.
            var tagOnly = new ComponentCodecRegistry();
            tagOnly.Register(ComponentCodec<FormatWorld.Tag>.Blittable("fix:tag", 1, ComponentCodecFlags.Persistent));
            using (var world = new HostedWorld(FormatWorld.Options(root, codecs: tagOnly)))
            {
                FormatWorld.LoadAll(world);
                Assert.True(world.Entities.TryGetByPersistentId(11, out Entity entity));
                world.Entities.Get<FormatWorld.Tag>(entity).Value++;
                world.SaveAll();
                Assert.Equal(null, world.SaveProblem);
            }

            // No codecs at all: the stored section is written back as it is.
            using (var world = new HostedWorld(FormatWorld.Options(root) with { Codecs = null }))
            {
                FormatWorld.LoadAll(world);
                world.SaveAll(SaveMode.Full);
            }

            using (var world = new HostedWorld(FormatWorld.Options(root, codecs: Codecs(2))))
            {
                FormatWorld.LoadAll(world);
                Check(world, 11, 130, 4, 1120);
                Check(world, 12, -7, -8, -1120);
                world.SaveAll();
            }

            Assert.Throws<StorageVersionException>(() => new HostedWorld(FormatWorld.Options(root)));
            using (var world = new HostedWorld(FormatWorld.Options(root, codecs: Codecs(2))))
            {
                FormatWorld.LoadAll(world);
                Check(world, 11, 130, 4, 1120);
            }
        });

        static void Check(HostedWorld world, ulong id, int x, int z, int tag)
        {
            Assert.True(world.Entities.TryGetByPersistentId(id, out Entity entity));
            FormatWorld.Spot spot = world.Entities.Get<FormatWorld.Spot>(entity);
            Assert.Equal((x, z, tag), (spot.X, spot.Z, world.Entities.Get<FormatWorld.Tag>(entity).Value));
        }
    }

    /// <summary>Version 2 of the tag codec multiplies the number by 10. Version 1 is still readable.</summary>
    private static ComponentCodecRegistry Codecs(ushort version)
    {
        var codecs = new ComponentCodecRegistry();
        codecs.Register(FormatWorld.SpotCodec());
        codecs.Register(ComponentCodec<FormatWorld.Tag>.Blittable("fix:tag", version, ComponentCodecFlags.Persistent,
            static (ref ByteReader r, ushort _) => new FormatWorld.Tag { Value = r.ReadI32() * 10 }));
        return codecs;
    }

    [Test]
    public static void ASaveOfANewerGameIsRefused()
    {
        FormatWorld.With("format1", (root, _) =>
        {
            using (var world = new HostedWorld(FormatWorld.Options(root) with { SaveVersion = 3 }))
            {
                Assert.Equal(0u, world.StoredSaveVersion);
            }

            string[] before = Files(root);
            StorageVersionException error = Assert.Throws<StorageVersionException>(() => new HostedWorld(FormatWorld.Options(root) with { SaveVersion = 2 }));
            Assert.True(error.Message.Contains('3') && error.Message.Contains('2'), error.Message);
            WorldMismatchException other = Assert.Throws<WorldMismatchException>(() =>
                new HostedWorld(FormatWorld.Options(root) with { SaveVersion = 3, Generator = new FormatWorld.Ground(2) }));
            Assert.True(other.Message.Contains("version 1", StringComparison.Ordinal) && other.Message.Contains("version 2", StringComparison.Ordinal), other.Message);
            Assert.SequenceEqual(before, Files(root));
            using var again = new HostedWorld(FormatWorld.Options(root) with { SaveVersion = 5 });
            Assert.Equal(3u, again.StoredSaveVersion);
        });
    }

    [Test]
    public static void AnUpgradeCopiesTheWorldFirstAndCanBeUndone()
    {
        FormatWorld.With("format1", (root, expected) =>
        {
            string[] before = Files(root);
            var files = new StoppingFileSystem(new PhysicalFileSystem()) { Free = 1000 };
            IOException error = Assert.Throws<IOException>(() => new HostedWorld(FormatWorld.Options(root) with { FileSystem = files }));
            Assert.True(error.Message.Contains("free", StringComparison.Ordinal), error.Message);
            Assert.SequenceEqual(before, Files(root));

            var progress = new List<double>();
            using (new HostedWorld(FormatWorld.Options(root) with { UpgradeProgress = progress.Add })) { }
            Assert.True(progress.Count > 1 && progress[^1] == 1.0);
            WorldBackup copy = WorldDirectory.Backups(new PhysicalFileSystem(), root).Single();
            WorldDirectory.Restore(new PhysicalFileSystem(), root, copy.Name);
            Assert.SequenceEqual(before, Files(root));
            using var world = new HostedWorld(FormatWorld.Options(root));
            FormatWorld.LoadAll(world);
            Assert.SequenceEqual(expected, FormatWorld.Dump(world).ToArray());
        });
    }

    [Test]
    public static void AStopAtAnyWriteOfAnUpgradeLosesNothing()
    {
        bool stopped = true;
        for (int allowed = 0; stopped; allowed++)
        {
            FormatWorld.With("format1", (root, expected) =>
            {
                var files = new StoppingFileSystem(new PhysicalFileSystem());
                files.StopAfter(allowed);
                try
                {
                    new HostedWorld(FormatWorld.Options(root) with { FileSystem = files }).Dispose();
                }
                catch (IOException)
                {
                }

                stopped = files.Stopped;
                using var world = new HostedWorld(FormatWorld.Options(root));
                FormatWorld.LoadAll(world);
                Assert.Equal(0, world.Quarantined.Count);
                Assert.False(world.OpenedPreviousSave);
                Assert.SequenceEqual(expected, FormatWorld.Dump(world).ToArray());
            });
            Assert.True(allowed < 100);
        }
    }

    [Test]
    public static void ABrokenWorldRecordIsRefused()
    {
        WorldRecord record = WorldRecord.Create(FormatWorld.Options("unused"));
        MaterialRegistry game = FormatWorld.Registry(FormatWorld.Materials, FormatWorld.Blocks);
        record.Palette.Bind(game, out _, out _);
        HostedWorldOptions options = FormatWorld.Options("unused") with { SaveVersion = 9 };
        record.Update(options);
        byte[] good = record.Encode();
        Assert.SequenceEqual(good, WorldRecord.Decode(good).Encode());
        Assert.False(WorldRecord.Decode(good).Update(options));
        for (int n = 0; n < good.Length; n++)
        {
            byte[] cut = good[..n];
            Assert.Throws<StorageCorruptException>(() => WorldRecord.Decode(cut));
        }

        // The checksums stop random damage, so the readers behind them get theirs with a right one.
        Section[] sections = SectionReader.Parse(good);
        for (int part = 0; part < sections.Length; part++)
        {
            for (int at = 0; at < sections[part].Payload.Length; at++)
            {
                foreach (byte value in new byte[] { 0, 1, 0x7F, 0x80, 0xFF })
                {
                    byte[] payload = (byte[])sections[part].Payload.Clone();
                    payload[at] = value;
                    var w = new SectionWriter();
                    for (int i = 0; i < sections.Length; i++) w.Add(sections[i].Id, sections[i].Version, i == part ? payload : sections[i].Payload);
                    try
                    {
                        WorldRecord.Decode(w.Build());
                    }
                    catch (StorageCorruptException)
                    {
                    }
                }
            }
        }
    }

    [Test]
    public static void ARegionWithAnUnknownSectionIsDamagedAndKept()
    {
        FormatWorld.With("format1", (root, _) =>
        {
            using (new HostedWorld(FormatWorld.Options(root))) { }
            using (WorldDirectory directory = WorldDirectory.Open(root))
            {
                directory.ReadRegion(default, out byte[]? payload);
                var w = new SectionWriter();
                foreach (Section s in SectionReader.Parse(payload)) w.Copy(s);
                w.Add(9, 1, [1, 2, 3]);
                var snapshot = new WorldSnapshot();
                snapshot.SetRegion(default, w.Build());
                directory.Commit(snapshot).GetAwaiter().GetResult();
            }

            using var world = new HostedWorld(FormatWorld.Options(root));
            Assert.False(world.EnsureRegionLoaded(default));
            Assert.True(world.Quarantined.Contains(default));
        });
    }

    /// <summary>Water that is still falling when the world closes ends up as it would have without the break.</summary>
    [Test]
    public static void FlowingWaterGoesOnAfterAReopen()
    {
        ulong[] ends = new ulong[2];
        for (int run = 0; run < 2; run++)
        {
            string root = Path.Combine(Path.GetTempPath(), "rs-format-" + Guid.NewGuid().ToString("N"));
            try
            {
                var world = new HostedWorld(FormatWorld.Options(root));
                Assert.Equal(0, Directory.GetDirectories(Path.Combine(root, "backups")).Length, "a new world needs no copy");
                world.EnsureRegionLoaded(default);
                world.FluidSimulator.AddSource(new Int3(60, 30, 60), FormatWorld.Material(world.Voxels.Materials, "fix:water"));
                for (int part = 0; part < 6; part++)
                {
                    world.SetFocus([new Double3(60, 5, 60)]);
                    for (int i = 0; i < 25; i++) world.Tick();
                    if (run == 0) continue;
                    int before = world.FluidSimulator.Levels.Count;
                    world.Dispose();
                    world = new HostedWorld(FormatWorld.Options(root));
                    world.EnsureRegionLoaded(default);
                    Assert.Equal(before, world.FluidSimulator.Levels.Count);
                }

                world.SetFocus([new Double3(60, 5, 60)]);
                for (int i = 0; i < 600; i++) world.Tick();
                Assert.True(world.FluidSimulator.Levels.Count > 40);
                ends[run] = world.FluidSimulator.Levels.Hash();
                world.Dispose();
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        Assert.Equal(ends[0], ends[1]);
    }

    /// <summary>Every file outside of the copies, with its content.</summary>
    private static string[] Files(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f))
            .Where(f => f != "world.lock" && !f.StartsWith("backups", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(f => f + " " + Convert.ToHexString(File.ReadAllBytes(Path.Combine(root, f))))
            .ToArray();
}
