using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Storage;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Regions;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Format 3 comes with what needs it, and only then.</summary>
public static class HostingFillFormatTests
{
    private static ushort Format(string root) => ManifestCodec.Decode(File.ReadAllBytes(Path.Combine(root, "manifest.rsm"))).Format;

    private static string[] DataFiles(string root) => Directory.GetFiles(root, "*.rs?", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(root, f)).Where(f => !f.StartsWith("manifest", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

    /// <summary>File names hold a hash of the content, so equal names are equal bytes.</summary>
    [Test]
    public static void AWorldWithoutFillsHasTheFilesOfFormat2()
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-format-" + Guid.NewGuid().ToString("N"));
        try
        {
            FormatWorld.Build(root, fills: false);
            Assert.SequenceEqual(DataFiles(FormatWorld.Folder("format2")), DataFiles(root));
            Assert.Equal((ushort)2, Format(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            File.Delete(root + ".txt");
        }
    }

    [Test]
    public static void AWorldOfFormat2IsNotUpgradedUntilItNeedsTo()
    {
        FormatWorld.With("format2", (root, expected) =>
        {
            byte[] manifest = File.ReadAllBytes(Path.Combine(root, "manifest.rsm"));
            using (var world = new HostedWorld(FormatWorld.Options(root)))
            {
                FormatWorld.LoadAll(world);
                world.SaveAll();
            }

            Assert.SequenceEqual(manifest, File.ReadAllBytes(Path.Combine(root, "manifest.rsm")));
            Assert.Equal(0, WorldDirectory.Backups(new PhysicalFileSystem(), root).Count);

            // A new layered material alone, an edit, and a full save: still format 2.
            using (var world = new HostedWorld(FormatWorld.NewOptions(root)))
            {
                FormatWorld.LoadAll(world);
                world.Voxels.Fill(new Int3(8, 8, 8), FormatWorld.Material(world.Voxels.Materials, "fix:sand"));
                world.SaveAll(SaveMode.Full);
                Assert.Equal((ushort)2, Format(root));

                world.Voxels.SetSurface(8, 8, new Fixed(9 * 256 - 1), MaterialId.Air);
                world.SaveAll();
                Assert.Equal((ushort)3, Format(root));
                Assert.False(File.Exists(Path.Combine(root, "manifest.prev.rsm")), "an older engine could fall back to it");

                // It does not fall again.
                world.Voxels.Excavate(new Int3(8, 8, 8));
                world.SaveAll();
                Assert.Equal((ushort)3, Format(root));
                Assert.True(File.Exists(Path.Combine(root, "manifest.prev.rsm")));
            }

            Assert.Equal(0, WorldDirectory.Backups(new PhysicalFileSystem(), root).Count);
            using var again = new HostedWorld(FormatWorld.Options(root));
            FormatWorld.LoadAll(again);
            Assert.SequenceEqual(expected, FormatWorld.Dump(again).ToArray());
        });
    }

    /// <summary>A stop at any write of the commit that raises the number leaves the world before or after it.</summary>
    [Test]
    public static void AStopWhileTheFormatRisesLosesNothing()
    {
        bool stopped = true;
        for (int allowed = 0; stopped; allowed++)
        {
            FormatWorld.With("format2", (root, expected) =>
            {
                string previous = Path.Combine(root, "manifest.prev.rsm");
                using (var world = new HostedWorld(FormatWorld.NewOptions(root)))
                {
                    FormatWorld.LoadAll(world);
                    foreach (int x in new[] { 50, 51 })
                    {
                        world.Voxels.SetBlock(new Int3(x, 5, 5), FormatWorld.Block(world.Voxels.Materials, "fix:brick"));
                        world.SaveAll();
                    }
                }

                Assert.True(File.Exists(previous), "there is no older manifest to lose");
                Assert.Equal((ushort)2, Format(root));
                var files = new RedStrata.Storage.Tests.StoppingFileSystem(new PhysicalFileSystem());
                using (var world = new HostedWorld(FormatWorld.NewOptions(root) with { FileSystem = files }))
                {
                    FormatWorld.LoadAll(world);
                    world.Voxels.SetSurface(8, 8, new Fixed(100), FormatWorld.Material(world.Voxels.Materials, "fix:sand"));
                    files.StopAfter(allowed);
                    try
                    {
                        world.SaveAll();
                    }
                    catch (IOException)
                    {
                    }
                }

                stopped = files.Stopped;
                Assert.True(Format(root) == 2 || !File.Exists(previous), "an older engine could fall back to it");
                using var after = new HostedWorld(FormatWorld.NewOptions(root));
                FormatWorld.LoadAll(after);
                Assert.Equal(0, after.Quarantined.Count);
                bool saved = after.Voxels.TerrainFill(new Int3(8, 0, 8)) == 100;
                Assert.Equal(saved ? (ushort)3 : (ushort)2, Format(root));
                Assert.Equal(expected.Length + 2 + (saved ? 1 : 0), FormatWorld.Dump(after).Count);
            });
            Assert.True(allowed < 100);
        }
    }

    /// <summary>No save is made: the region goes to disk only because the viewer went away.</summary>
    [Test]
    public static void UnloadingRaisesTheFormatToo()
    {
        foreach (bool fill in new[] { true, false })
        {
            FormatWorld.With("format2", (root, _) =>
            {
                RegionResidencyConfig quick = RegionResidencyConfig.Standard();
                quick = new RegionResidencyConfig(quick.MaxResident, 200_000_000, quick.MaxPinNanos, quick.HalfExtent, quick.Margin, quick.PrefetchNear,
                    quick.PrefetchFar, quick.MaxAttach, quick.MaxHeavyAttach, quick.HeavyBytes, quick.MaxDetach, quick.RegionLimit);
                var home = new RegionPos(0, 0);
                var soil = new FormatWorld.Soil();
                using var world = new HostedWorld(FormatWorld.NewOptions(root) with { RegionData = [soil], Residency = quick });
                bool gone = false;
                world.RegionUnloaded += pos => gone |= pos == home;
                world.EnsureRegionLoaded(home);
                if (fill)
                {
                    world.Voxels.SetSurface(8, 8, new Fixed(100), FormatWorld.Material(world.Voxels.Materials, "fix:sand"));
                }
                else
                {
                    soil.Values[home] = 9;
                    world.MarkRegionChanged(home);
                }

                Assert.Equal((ushort)2, Format(root));
                world.SetFocus([new Double3(5000, 5, 0)]);
                for (int i = 0; i < 5000 && !gone; i++)
                {
                    world.Tick();
                    System.Threading.Thread.Sleep(1);
                }

                Assert.True(gone, "the region stayed");
                Assert.Equal((ushort)3, Format(root));
                soil.Values.Clear();
                world.EnsureRegionLoaded(home);
                Assert.Equal(fill ? (byte)100 : (byte)0, world.Voxels.TerrainFill(new Int3(8, 0, 8)));
                Assert.Equal(fill ? 0 : 9, soil.Values.GetValueOrDefault(home));
            });
        }
    }

    /// <summary>The material loses the flag, or goes completely, and comes back: its heights are still in the file.</summary>
    [Test]
    public static void FillsSurviveAVersionOfTheGameWithoutTheFlag()
    {
        FormatWorld.With("format3", (root, expected) =>
        {
            MaterialRegistry cubes = new();
            foreach (string key in FormatWorld.NewMaterials) cubes.RegisterMaterial(key, key == "fix:water" ? MaterialFlags.Fluid : MaterialFlags.Solid);
            using (var world = new HostedWorld(FormatWorld.Options(root, cubes)))
            {
                FormatWorld.LoadAll(world);
                Assert.True(world.Voxels.TryGetSurface(40, 3, out Fixed top, out _));
                Assert.Equal(10 * 256, top.Raw);
                world.Voxels.SetSpan(new Int3(40, 20, 3), FormatWorld.Material(world.Voxels.Materials, "fix:rock"), default); // another cell of the column
                world.SaveAll(SaveMode.Full);
            }

            using (var world = new HostedWorld(FormatWorld.Options(root, FormatWorld.Registry(["fix:rock"], []))))
            {
                FormatWorld.LoadAll(world);
                world.Voxels.SetSpan(new Int3(40, 20, 3), default, default);
                world.SaveAll(SaveMode.Full);
            }

            var soil = new FormatWorld.Soil();
            using var back = new HostedWorld(FormatWorld.NewOptions(root) with { RegionData = [soil] });
            FormatWorld.LoadAll(back);
            Assert.SequenceEqual(expected, FormatWorld.Dump(back).ToArray());
            Assert.Equal(101, soil.Values[new RegionPos(1, -1)]); // nobody knew the key in between
        });
    }

    /// <summary>Edits of a region that is not loaded keep the real heights when they are made again on the stored land.</summary>
    [Test]
    public static void WaitingEditsKeepRealHeights()
    {
        FormatWorld.With("format3", (root, _) =>
        {
            var low = new Int3(41, 0, 3);
            Int3 high = low + Int3.UnitY;
            using (var world = new HostedWorld(FormatWorld.NewOptions(root)))
            {
                FormatWorld.LoadAll(world);
                world.Voxels.SetSpan(low, FormatWorld.Material(world.Voxels.Materials, "fix:rock"), default);
                world.Voxels.SetSpan(high, FormatWorld.Material(world.Voxels.Materials, "fix:rock"), default);
                world.SaveAll();
            }

            foreach (bool lowFirst in new[] { true, false })
            {
                using var world = new HostedWorld(FormatWorld.NewOptions(root));
                MaterialId sand = FormatWorld.Material(world.Voxels.Materials, "fix:sand");
                if (lowFirst) world.Voxels.SetSpan(low, sand, default, 77);
                world.Voxels.Excavate(high);
                if (!lowFirst) world.Voxels.SetSpan(low, sand, default, 77);
                Assert.Equal((byte)77, world.Voxels.Cell(low).Fill);
                Assert.True(world.EnsureLoaded(low));
                Assert.Equal((byte)77, world.Voxels.Cell(low).Fill, "low first: " + lowFirst);
                Assert.True(world.Voxels.Cell(high).Material.IsAir);
            }
        });
    }

    /// <summary>Land that was put on a waiting partly filled cell made it full, also when that land is gone again.</summary>
    [Test]
    public static void WaitingEditsRememberThatACellWasClosed()
    {
        FormatWorld.With("format3", (root, _) =>
        {
            var low = new Int3(41, 0, 3);
            using var world = new HostedWorld(FormatWorld.NewOptions(root));
            MaterialId sand = FormatWorld.Material(world.Voxels.Materials, "fix:sand");
            world.Voxels.Excavate(low + Int3.UnitY);
            world.Voxels.SetSpan(low, sand, default, 77);
            world.Voxels.Fill(low + Int3.UnitY, sand);
            world.Voxels.Excavate(low + Int3.UnitY);
            Assert.Equal((byte)0, world.Voxels.Cell(low).Fill);
            Assert.True(world.EnsureLoaded(low));
            Assert.Equal((byte)0, world.Voxels.Cell(low).Fill);
            Assert.Equal(sand, world.Voxels.Cell(low).Material);
        });
    }
}
