using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;

namespace RedStrata.Hosting.Tests;

/// <summary>Data of the game in a region: <see cref="IRegionData"/> and <see cref="HostedWorld.RegionLoaded"/>.</summary>
public static class HostingRegionDataTests
{
    private static readonly RegionPos Home = new(0, 0);

    /// <summary>Bytes for each region, with what a test needs to break.</summary>
    private sealed class Bytes(string key, ushort version = 1, int max = 100) : IRegionData
    {
        public readonly Dictionary<RegionPos, byte[]> Values = new();
        public readonly List<ushort> Versions = new();
        public Exception? WriteError;
        public Exception? ReadError;
        public Action<RegionPos>? OnRead;
        public readonly List<RegionPos> Unloaded = new();
        public HostedWorld? World;
        public string Key { get; set; } = key;
        public ushort Version { get; set; } = version;
        public int MaxBytes { get; set; } = max;

        public void Attach(HostedWorld world) => World = world;

        public void Unload(RegionPos region)
        {
            Unloaded.Add(region);
            Values.Remove(region);
        }

        public bool Write(RegionPos region, ByteWriter output)
        {
            if (WriteError is not null) throw WriteError;
            if (!Values.TryGetValue(region, out byte[]? value)) return false;
            output.WriteBytes(value);
            return true;
        }

        public void Read(RegionPos region, ushort stored, ReadOnlySpan<byte> data)
        {
            Versions.Add(stored);
            Values[region] = data.ToArray();
            OnRead?.Invoke(region);
            if (ReadError is not null) throw ReadError;
        }
    }

    private static void InTemp(Action<string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-data-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static HostedWorld Open(string root, params IRegionData[] data) => new(FormatWorld.Options(root) with { RegionData = data });

    private static void Store(string root, Bytes data, params byte[] value)
    {
        using HostedWorld world = Open(root, data);
        world.EnsureRegionLoaded(Home);
        data.Values[Home] = value;
        world.MarkRegionChanged(Home);
        Assert.Equal(1, world.UnsavedRegionCount);
        world.SaveAll();
        Assert.Equal(0, world.UnsavedRegionCount);
        Assert.Equal(1, world.LastSaveStagedRegionCount);
        world.SaveAll();
        Assert.Equal(0, world.LastSaveStagedRegionCount);
    }

    [Test]
    public static void DataComesBackAndUnknownKeysStay()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:b", 3), 1, 2, 3);
            Store(root, new Bytes("game:a"), 9);
            Store(root, new Bytes("game:c"));

            var a = new Bytes("game:a");
            var b = new Bytes("game:b", 4);
            using (HostedWorld world = Open(root, b, a))
            {
                world.EnsureRegionLoaded(Home);
                Assert.SequenceEqual(new byte[] { 9 }, a.Values[Home]);
                Assert.SequenceEqual(new byte[] { 1, 2, 3 }, b.Values[Home]);
                Assert.Equal((ushort)3, b.Versions[0]);

                // Nothing to store any more: the entry goes, the unknown empty one stays.
                a.Values.Clear();
                b.Values.Clear();
                world.MarkRegionChanged(Home);
            }

            var c = new Bytes("game:c");
            a = new Bytes("game:a");
            using (HostedWorld world = Open(root, a, c))
            {
                world.EnsureRegionLoaded(Home);
                Assert.Equal(0, a.Versions.Count);
                Assert.Equal(0, c.Values[Home].Length);
                c.Values.Clear();
                world.MarkRegionChanged(Home);
            }

            Assert.Equal(0, Directory.GetFiles(Path.Combine(root, "regions"), "r.0.0.*").Length - Kept(root), "an empty region has no file");
        });

        // The save before the last one keeps its files.
        static int Kept(string root) => File.Exists(Path.Combine(root, "manifest.prev.rsm")) ? 1 : 0;
    }

    [Test]
    public static void ANewerVersionIsRefusedAndNeverOverwritten()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:b", 3), 1, 2, 3);
            string file = Directory.GetFiles(Path.Combine(root, "regions")).Single();
            var old = new Bytes("game:b", 2);
            using (HostedWorld world = Open(root, old))
            {
                int loaded = 0;
                int unloaded = 0;
                world.RegionLoaded += _ => loaded++;
                world.RegionUnloaded += _ => unloaded++;
                Assert.False(world.EnsureRegionLoaded(Home));
                Assert.True(world.Quarantined.Contains(Home));
                Assert.Equal(0, old.Versions.Count);
                Assert.Equal((0, 0), (loaded, unloaded));
                Assert.Throws<InvalidOperationException>(() => world.MarkRegionChanged(Home));
                world.Voxels.SetBlock(new Int3(3, 3, 3), new BlockStateId(1));
                world.SaveAll(SaveMode.Full);
            }

            Assert.True(File.Exists(file));
            var now = new Bytes("game:b", 3);
            using HostedWorld again = Open(root, now);
            Assert.True(again.EnsureRegionLoaded(Home));
            Assert.SequenceEqual(new byte[] { 1, 2, 3 }, now.Values[Home]);
        });
    }

    [Test]
    public static void AnErrorWhileReadingTakesTheRegionBack()
    {
        InTemp(root =>
        {
            var tag = new Bytes("game:a");
            Store(root, tag, 5);
            using (HostedWorld world = Open(root, tag))
            {
                world.EnsureRegionLoaded(Home);
                world.Voxels.SetBlock(new Int3(3, 3, 3), new BlockStateId(1));
            }

            var broken = new Bytes("game:a") { ReadError = new InvalidDataException("no") };
            using (HostedWorld world = Open(root, broken))
            {
                var events = new List<string>();
                world.RegionLoaded += p => events.Add("in " + p);
                world.RegionUnloaded += p => events.Add("out " + p);
                Assert.False(world.EnsureRegionLoaded(Home));
                Assert.Equal("out " + Home, string.Join(",", events));
                Assert.True(world.Voxels.Cell(new Int3(3, 3, 3)).Block.IsNone);
            }

            using (HostedWorld world = Open(root, new Bytes("game:a", max: 0x100)))
            {
                Assert.True(world.EnsureRegionLoaded(Home));
                Assert.False(world.Voxels.Cell(new Int3(3, 3, 3)).Block.IsNone);
            }
        });
    }

    /// <summary>A game that converts older data marks the region from inside Read, and the next save writes the new version.</summary>
    [Test]
    public static void ReadMayMarkItsRegion()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:a"), 5);
            var data = new Bytes("game:a", 2);
            using (HostedWorld world = Open(root, data))
            {
                int loaded = 0;
                world.RegionLoaded += _ => loaded++;
                data.OnRead = pos =>
                {
                    data.Values[pos] = [6, 7];
                    world.MarkRegionChanged(pos);
                    Assert.Throws<InvalidOperationException>(() => world.MarkRegionChanged(new RegionPos(1, 0)));
                };
                Assert.True(world.EnsureRegionLoaded(Home));
                Assert.Equal(1, loaded);
                Assert.Equal(1, world.UnsavedRegionCount);
                Assert.True(world.EnsureRegionLoaded(new RegionPos(1, 0)));
                Assert.Equal(1, world.UnsavedRegionCount, "the mark is for one region");
                world.SaveAll();
                Assert.Equal(1, world.LastSaveStagedRegionCount);
                Assert.Equal(0, world.UnsavedRegionCount);
            }

            data = new Bytes("game:a", 3);
            using (HostedWorld world = Open(root, data))
            {
                Assert.True(world.EnsureRegionLoaded(Home));
                Assert.SequenceEqual(new ushort[] { 2 }, data.Versions.ToArray());
                Assert.SequenceEqual(new byte[] { 6, 7 }, data.Values[Home]);
                Assert.Equal(0, world.UnsavedRegionCount);
            }
        });
    }

    /// <summary>The data knows its world without a second step, and forgets a region that goes, stored or not.</summary>
    [Test]
    public static void DataIsAttachedAndUnloaded()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:a"), 5);
            var data = new Bytes("game:a");
            RegionPos next = new(1, 0);
            using (var world = new HostedWorld(FormatWorld.Options(root) with { RegionData = [data], Residency = HostingEntitySaveTests.Eager(5), BlockOnWrites = true }))
            {
                Assert.True(ReferenceEquals(world, data.World));
                var events = new List<RegionPos>();
                world.RegionUnloaded += pos =>
                {
                    Assert.False(data.Values.ContainsKey(pos), "the data goes first");
                    events.Add(pos);
                };
                Assert.True(world.EnsureRegionLoaded(Home) && world.EnsureRegionLoaded(next));
                data.Values[Home] = [7];
                data.World!.MarkRegionChanged(Home);
                world.SetFocus([new Double3(5000, 5, 5000)]);
                for (int i = 0; i < 400 && world.IsRegionResident(Home) | world.IsRegionResident(next); i++) world.Tick();
                Assert.SequenceEqual(events, data.Unloaded);
                Assert.True(events.Contains(Home) && events.Contains(next));
                Assert.True(world.EnsureRegionLoaded(Home));
                Assert.SequenceEqual(new byte[] { 7 }, data.Values[Home], "saved before it went");
            }

            data = new Bytes("game:a") { ReadError = new InvalidDataException("no") };
            using (HostedWorld world = Open(root, data))
            {
                Assert.False(world.EnsureRegionLoaded(Home));
                Assert.SequenceEqual([Home], data.Unloaded);
                Assert.Equal(0, data.Values.Count);
            }

            data = new Bytes("game:a");
            var broken = new FailingData();
            Assert.Throws<NotSupportedException>(() => _ = Open(root, broken));
            using HostedWorld again = Open(root, data); // the directory is free again
        });
    }

    private sealed class FailingData : IRegionData
    {
        public string Key => "game:b";
        public ushort Version => 1;
        public int MaxBytes => 1;
        public void Attach(HostedWorld world) => throw new NotSupportedException();
        public bool Write(RegionPos region, ByteWriter output) => false;
        public void Read(RegionPos region, ushort version, ReadOnlySpan<byte> data) { }
    }

    [Test]
    public static void AnAreaLoadsAsAWhole()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:a"), 5);
            using HostedWorld world = Open(root, new Bytes("game:a") { ReadError = new InvalidDataException("no") });
            Assert.Equal(AreaLoad.Loaded, world.EnsureAreaLoaded(-3, -200, -1, -1));
            Assert.True(world.IsRegionResident(new RegionPos(-1, -1)) && world.IsRegionResident(new RegionPos(-1, -2)));
            Assert.Equal(AreaLoad.Damaged, world.EnsureAreaLoaded(-3, -3, 2, 2));
            Assert.Equal(AreaLoad.Damaged, world.EnsureAreaLoaded(2, 2, 2, 2), "also the second time");
            Assert.Equal(AreaLoad.Loaded, world.EnsureAreaLoaded(128, 0, 128 * 5 - 1, 128 * 4 - 1));
            Assert.Throws<ArgumentException>(() => world.EnsureAreaLoaded(127, 0, 128 * 5 - 1, 128 * 4 - 1));
            Assert.Throws<ArgumentException>(() => world.EnsureAreaLoaded(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue));
            Assert.Throws<ArgumentException>(() => world.EnsureAreaLoaded(5, 0, 4, 0));
        });
    }

    [Test]
    public static void AnAreaThatCannotBeReadCanWorkLater()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:a"), 5);
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "r.0.0.");
            using var world = new HostedWorld(FormatWorld.Options(root) with { FileSystem = files, RegionData = [new Bytes("game:a")] });
            files.FailReads(int.MaxValue);
            Assert.Equal(AreaLoad.NotReadable, world.EnsureAreaLoaded(-1, 0, 1, 0));
            files.FailReads(0);
            AreaLoad result = AreaLoad.NotReadable;
            for (int i = 0; i < 1000 && result != AreaLoad.Loaded; i++)
            {
                world.Tick();
                result = world.EnsureAreaLoaded(-1, 0, 1, 0);
            }

            Assert.Equal(AreaLoad.Loaded, result);
        });
    }

    /// <summary>A mark of a region that then fails to load does not stay for it or for the next one.</summary>
    [Test]
    public static void AMarkGoesWithAFailedLoad()
    {
        InTemp(root =>
        {
            Store(root, new Bytes("game:a"), 5);
            byte[] manifest = File.ReadAllBytes(Path.Combine(root, "manifest.rsm"));
            var data = new Bytes("game:a", 2) { ReadError = new InvalidDataException("no") };
            using (HostedWorld world = Open(root, data))
            {
                data.OnRead = world.MarkRegionChanged;
                Assert.False(world.EnsureRegionLoaded(Home));
                Assert.True(world.Quarantined.Contains(Home));
                Assert.Throws<InvalidOperationException>(() => world.MarkRegionChanged(Home));
                Assert.True(world.EnsureRegionLoaded(new RegionPos(1, 0)));
                Assert.Equal(0, world.UnsavedRegionCount);
                world.SaveAll();
            }

            Assert.SequenceEqual(manifest, File.ReadAllBytes(Path.Combine(root, "manifest.rsm")));
        });
    }

    /// <summary>Key, version and limit count as they were when the world opened.</summary>
    [Test]
    public static void SettingsAreReadOnce()
    {
        InTemp(root =>
        {
            var data = new Bytes("game:a", 2, 4);
            using (HostedWorld world = Open(root, data))
            {
                data.Key = "not a key";
                data.Version = 9;
                data.MaxBytes = 1;
                world.EnsureRegionLoaded(Home);
                data.Values[Home] = [1, 2, 3, 4];
                world.MarkRegionChanged(Home);
                world.SaveAll();
                Assert.Equal(null, world.SaveProblem);
            }

            data = new Bytes("game:a", 2, 4);
            using HostedWorld again = Open(root, data);
            data.Version = 1;
            Assert.True(again.EnsureRegionLoaded(Home));
            Assert.SequenceEqual(new ushort[] { 2 }, data.Versions.ToArray());
            Assert.Equal(4, data.Values[Home].Length);
        });
    }

    /// <summary>Kinds that nobody registered count too. The region keeps what is on disk, and the others are saved.</summary>
    [Test]
    public static void ARegionTakesAtMost1024Kinds()
    {
        InTemp(root =>
        {
            IRegionData[] Kinds(string prefix, int count) => Enumerable.Range(0, count).Select(i =>
            {
                var data = new Bytes(prefix + i);
                data.Values[Home] = [(byte)i];
                return (IRegionData)data;
            }).ToArray();

            void SaveWith(IRegionData[] kinds, bool fits)
            {
                using HostedWorld world = Open(root, kinds);
                Assert.True(world.EnsureRegionLoaded(Home));
                world.EnsureRegionLoaded(new RegionPos(1, 0));
                world.MarkRegionChanged(Home);
                world.Voxels.SetBlock(new Int3(130, 3, 3), new BlockStateId((ushort)(fits ? 1 : 2)));
                world.SaveAll();
                Assert.Equal(fits ? 0 : 1, world.UnsavedRegionCount);
                Assert.Equal(fits, world.SaveProblem is null, world.SaveProblem ?? "no problem reported");
                Assert.Equal(1 + (fits ? 1 : 0), world.LastSaveStagedRegionCount);
            }

            SaveWith(Kinds("a", 40), true);
            SaveWith(Kinds("b", 985), false);
            SaveWith(Kinds("b", 984), true);

            var last = new Bytes("a39");
            using HostedWorld after = Open(root, last);
            Assert.True(after.EnsureRegionLoaded(Home));
            Assert.SequenceEqual(new byte[] { 39 }, last.Values[Home]);
        });
    }

    /// <summary>Each kind stays below its own limit, but together they are more than a region may take.</summary>
    [Test]
    public static void ARegionAbove64MiBIsHeldBack()
    {
        InTemp(root =>
        {
            const int Size = 16 * 1024 * 1024;
            Bytes[] kinds = [new("a", max: Size), new("b", max: Size), new("c", max: Size), new("d", max: Size)];
            using (HostedWorld world = Open(root, kinds))
            {
                world.EnsureRegionLoaded(Home);
                world.EnsureRegionLoaded(new RegionPos(1, 0));
                foreach (Bytes kind in kinds) kind.Values[Home] = new byte[Size];
                world.MarkRegionChanged(Home);
                world.Voxels.SetBlock(new Int3(130, 3, 3), new BlockStateId(1));
                world.SaveAll();
                Assert.True(world.SaveProblem is not null);
                Assert.Equal(1, world.UnsavedRegionCount, "only the other region is saved");

                kinds[3].Values[Home] = [7];
                world.SaveAll();
                Assert.Equal(null, world.SaveProblem);
                Assert.Equal(0, world.UnsavedRegionCount);
            }

            foreach (Bytes kind in kinds) kind.Values.Clear();
            using HostedWorld again = Open(root, kinds);
            Assert.True(again.EnsureRegionLoaded(Home));
            Assert.Equal((Size, 1), (kinds[0].Values[Home].Length, kinds[3].Values[Home].Length));
            again.EnsureRegionLoaded(new RegionPos(1, 0));
            Assert.False(again.Voxels.Cell(new Int3(130, 3, 3)).Block.IsNone);
        });
    }

    [Test]
    public static void ARegionWhoseDataCannotBeWrittenIsHeldBack()
    {
        InTemp(root =>
        {
            var data = new Bytes("game:a", max: 4);
            using (HostedWorld world = Open(root, data))
            {
                world.EnsureRegionLoaded(Home);
                world.EnsureRegionLoaded(new RegionPos(1, 0));
                world.Voxels.SetBlock(new Int3(3, 3, 3), new BlockStateId(1));
                world.Voxels.SetBlock(new Int3(130, 3, 3), new BlockStateId(1));
                foreach (Action fail in new Action[] { () => data.WriteError = new InvalidOperationException("no"), () => data.Values[Home] = new byte[5] })
                {
                    fail();
                    world.MarkRegionChanged(Home);
                    world.SaveAll();
                    Assert.True(world.SaveProblem is not null);
                    Assert.True(world.UnsavedRegionCount >= 1);
                    data.WriteError = null;
                }

                data.Values[Home] = new byte[4];
                world.SaveAll();
                Assert.Equal(null, world.SaveProblem);
                Assert.Equal(0, world.UnsavedRegionCount);
            }

            using HostedWorld again = Open(root, data = new Bytes("game:a"));
            again.EnsureRegionLoaded(Home);
            Assert.Equal(4, data.Values[Home].Length);
            Assert.False(again.Voxels.Cell(new Int3(3, 3, 3)).Block.IsNone);
        });
    }

    /// <summary>Regions come and go with a viewer: each is announced once with everything in it, and its data survives.</summary>
    [Test]
    public static void LoadedAndUnloadedComeInPairs()
    {
        InTemp(root =>
        {
            var data = new Bytes("game:a");
            RegionResidencyConfig quick = RegionResidencyConfig.Standard();
            quick = new RegionResidencyConfig(quick.MaxResident, 200_000_000, quick.MaxPinNanos, quick.HalfExtent, quick.Margin, quick.PrefetchNear,
                quick.PrefetchFar, quick.MaxAttach, quick.MaxHeavyAttach, quick.HeavyBytes, quick.MaxDetach, quick.RegionLimit);
            using var world = new HostedWorld(FormatWorld.Options(root) with { RegionData = [data], Residency = quick });
            var inMemory = new HashSet<RegionPos>();
            var visits = new Dictionary<RegionPos, int>();
            world.RegionLoaded += pos =>
            {
                Assert.True(inMemory.Add(pos), pos + " twice");
                int before = data.Values.TryGetValue(pos, out byte[]? value) ? value[0] : 0;
                Assert.Equal(visits.GetValueOrDefault(pos), before, pos.ToString());
                visits[pos] = before + 1;
                data.Values[pos] = [(byte)(before + 1)];
                world.MarkRegionChanged(pos);
                var mark = new Int3(pos.X * 128 + 5, 5, pos.Z * 128 + 5);
                Assert.Equal(before == 0, world.Voxels.Cell(mark).Block.IsNone, pos.ToString());
                world.Voxels.SetBlock(mark, new BlockStateId(1));
            };
            world.RegionUnloaded += pos =>
            {
                Assert.True(inMemory.Remove(pos), pos + " was not there");
                data.Values.Remove(pos);
            };
            for (int trip = 0; trip < 3; trip++)
            {
                foreach (double x in new[] { 0.0, 5000 })
                {
                    world.SetFocus([new Double3(x, 5, 0)]);
                    for (int i = 0; i < 300; i++)
                    {
                        world.Tick();
                        System.Threading.Thread.Yield();
                    }

                    world.SaveAll();
                    Assert.Equal(world.LoadedRegionCount, inMemory.Count);
                    Assert.True(inMemory.Contains(WorldLayout.RegionOfCell((int)x, 0)));
                    Assert.False(inMemory.Contains(WorldLayout.RegionOfCell(5000 - (int)x, 0)));
                }
            }

            Assert.True(visits[Home] == 3, "visited " + visits[Home]);
        });
    }

    [Test]
    public static void BadRegistrationsAreRefused()
    {
        InTemp(root =>
        {
            foreach (IRegionData[] bad in new IRegionData[][]
            {
                [new Bytes("")], [new Bytes("a b")], [new Bytes("\u00e4")], [new Bytes(new string('a', 65))], [new Bytes("a", max: 0)],
                [new Bytes("a", max: 16 * 1024 * 1024 + 1)], [new Bytes("a"), new Bytes("a")],
                Enumerable.Range(0, 1025).Select(i => (IRegionData)new Bytes("k" + i)).ToArray(),
            })
            {
                Assert.Throws<ArgumentException>(() => Open(root, bad));
            }

            using HostedWorld world = Open(root, Enumerable.Range(0, 1024).Select(i => (IRegionData)new Bytes("k" + i)).ToArray());
        });
    }

    /// <summary>Damaged sections are refused before the game sees anything, and never cost more memory than they have bytes.</summary>
    [Test]
    public static void DamagedSectionsAreRefused()
    {
        var a = new Bytes("a");
        var b = new Bytes("b", 2);
        a.Values[Home] = [1, 2, 3];
        b.Values[Home] = new byte[90];
        byte[] good = new RegionDataSet([a, b, new Bytes("none")]).Write(Home)!;
        var random = new Random(4);
        int accepted = 0;
        for (int i = 0; i < 20_000; i++)
        {
            byte[] bytes;
            if (i < good.Length) bytes = good[..i];
            else
            {
                bytes = (byte[])good.Clone();
                for (int n = random.Next(1, 4); n > 0; n--) bytes[random.Next(random.Next(2) == 0 ? 12 : bytes.Length)] = (byte)random.Next(256);
            }

            var set = new RegionDataSet([a, new Bytes("b", 2)]);
            bool handedOut = false;
            long before = GC.GetAllocatedBytesForCurrentThread();
            try
            {
                set.Read(Home, bytes, ref handedOut);
                accepted++;
            }
            catch (WireFormatException)
            {
                Assert.False(handedOut);
            }

            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20_000);
            Assert.True(i >= good.Length || !handedOut);
        }

        Assert.True(accepted > 100);
        bool any = false;
        Assert.Throws<WireFormatException>(() => new RegionDataSet([]).Read(Home, [0], ref any));
    }
}
