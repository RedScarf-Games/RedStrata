using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Storage;
using RedStrata.Testing;

namespace RedStrata.Gameplay.Tests;

public static class CatalogTests
{
    private static void WithRoot(Action<string, ListSink, Logger> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-catalog-" + Guid.NewGuid().ToString("N"));
        var lines = new ListSink();
        try
        {
            body(root, lines, new Logger(lines, "test"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void Put(string root, string folder, byte[] marker, string markerName = "world.txt")
    {
        Directory.CreateDirectory(Path.Combine(root, folder));
        File.WriteAllBytes(Path.Combine(root, folder, markerName), marker);
    }

    private static void Put(string root, string folder, string marker) => Put(root, folder, Encoding.UTF8.GetBytes(marker));

    [Test]
    public static void ARussianNameSurvives()
    {
        WithRoot((root, lines, log) =>
        {
            var catalog = new SaveCatalog(root, log: log);
            Assert.Equal(0, catalog.List().Count);
            Assert.False(Directory.Exists(root), "listing makes nothing");

            DateTime before = DateTime.UtcNow;
            SavedWorld made = catalog.Create("Привет, Ёж 🦔!", ulong.MaxValue);
            Assert.Equal("Привет, Ёж 🦔!", made.Name);
            Assert.True(made.LastPlayedUtc >= before && made.LastPlayedUtc <= DateTime.UtcNow);
            Assert.True(Path.GetFileName(made.Directory).All(char.IsAscii), made.Directory);
            Assert.Equal(made, new SaveCatalog(root).List().Single());
            Assert.Equal(DateTimeKind.Utc, catalog.List()[0].LastPlayedUtc.Kind);
            Assert.Equal(0, lines.Lines.Count);

            using GameWorld world = GameWorld.Open(new TestWorld().Options() with { SaveDirectory = made.Directory, Seed = made.Seed });
            Assert.Equal(1, catalog.List().Count);
        });
    }

    [Test]
    public static void AWorldGoesBackToACopy()
    {
        WithRoot((root, lines, log) =>
        {
            var catalog = new SaveCatalog(root, log: log);
            SavedWorld saved = catalog.Create("one", 1);
            Assert.Equal(0, catalog.Backups(saved).Count);
            var cell = new Int3(3, 12, 3);
            var blocks = new HelloBlocks();
            var options = new GameWorldOptions(saved.Directory, 1, blocks.Set.Registry, new Flat(blocks)) { ViewRadius = 2 };
            using (GameWorld world = GameWorld.Open(options))
            {
                world.LoadArea(cell.ToDouble3());
                world.Voxels.Fill(cell, blocks.Brick);
                Assert.True(world.Save().Ok);
            }

            using (WorldDirectory directory = WorldDirectory.Open(saved.Directory)) directory.Backup();
            using (GameWorld world = GameWorld.Open(options))
            {
                world.LoadArea(cell.ToDouble3());
                world.Voxels.Excavate(cell);
                Assert.True(world.Save().Ok);
                Assert.Equal(WorldOpenError.InUse, Assert.Throws<WorldOpenException>(() => catalog.Restore(saved, catalog.Backups(saved)[0])).Reason);
            }

            Assert.Equal(0, catalog.Restore(saved, catalog.Backups(saved)[0]));
            Assert.Equal(2, catalog.Backups(saved).Count);
            Assert.Equal("one", catalog.List()[0].Name);
            using (GameWorld world = GameWorld.Open(options))
            {
                world.LoadArea(cell.ToDouble3());
                Assert.Equal(blocks.Brick, world.Voxels.Cell(cell).Material);
            }
        });
    }

    [Test]
    public static void NamesAreCleaned()
    {
        WithRoot((root, _, _) =>
        {
            var catalog = new SaveCatalog(root);
            foreach ((string given, string kept) in new[]
            {
                ("  a\nseed=5\r\tb  ", "aseed=5b"), ("", "World"), (" \u0001 ", "World"), ("CON", "CON"), ("..", ".."), ("../../x", "../../x"),
                (new string('ы', 40), new string('ы', 32)), (new string('a', 31) + "🦔", new string('a', 31)), ("x\ud83dy", "xy"),
                (new string('b', 31) + "  c", new string('b', 31)), ("name=q", "name=q"), ("a\u2028b", "ab"),
            })
            {
                SavedWorld world = catalog.Create(given, 7);
                Assert.Equal(kept, world.Name);
                Assert.Equal(Path.GetFullPath(root), Path.GetDirectoryName(Path.GetFullPath(world.Directory)));
                Assert.Equal(world, catalog.List().Single(w => w.Directory == world.Directory));
            }
        });
    }

    [Test]
    public static void EqualNamesGetTheirOwnFolders()
    {
        WithRoot((root, _, _) =>
        {
            var catalog = new SaveCatalog(root);
            var folders = new HashSet<string>();
            for (int i = 0; i < 4; i++) Assert.True(folders.Add(catalog.Create(i % 2 == 0 ? "One" : "one", 1).Directory.ToLowerInvariant()));
            Assert.Equal(4, catalog.List().Count);
        });
    }

    [Test]
    public static void BrokenMarkersAreSkippedAndLogged()
    {
        WithRoot((root, lines, log) =>
        {
            Put(root, "good", "\uFEFFname=Good\r\nmood=fine\r\nseed=3\r\nplayed=2020-05-06T07:08:09.0000000Z\r\n");
            Put(root, "long", "name=Long\nseed=1\n" + new string('#', 1024));
            Put(root, "noseed", "name=A\n");
            Put(root, "noname", "seed=1\n");
            Put(root, "badseed", "name=A\nseed=-1\n");
            Put(root, "hugeseed", "name=A\nseed=18446744073709551616\n");
            Put(root, "binary", [0x6e, 0xff, 0xfe, 0x00]);
            Put(root, "empty", "");
            Directory.CreateDirectory(Path.Combine(root, "not-a-world"));
            File.WriteAllText(Path.Combine(root, "stray.txt"), "x");

            SavedWorld world = new SaveCatalog(root, log: log).List().Single();
            Assert.Equal("Good", world.Name);
            Assert.Equal(3UL, world.Seed);
            Assert.Equal(new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc), world.LastPlayedUtc);
            Assert.Equal(7, lines.Count("is skipped"));
            Assert.Equal(7, lines.Lines.Count);
        });
    }

    /// <summary>Delve's markers have no time; the file time stands in until the world is played.</summary>
    [Test]
    public static void AnOldDelveMarkerLoads()
    {
        WithRoot((root, _, _) =>
        {
            Put(root, "My World-42", Encoding.UTF8.GetBytes("name=My World\nseed=42\n"), "delve-world.txt");
            string marker = Path.Combine(root, "My World-42", "delve-world.txt");
            var time = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(marker, time);
            Assert.Equal(0, new SaveCatalog(root).List().Count);

            var catalog = new SaveCatalog(root, "delve-world.txt");
            SavedWorld world = catalog.List().Single();
            Assert.Equal(new SavedWorld(Path.Combine(root, "My World-42"), "My World", 42, time), world);
            catalog.Touch(world);
            Assert.True(catalog.List().Single().LastPlayedUtc > time.AddYears(1));
        });
    }

    [Test]
    public static void NewestFirstAndAtMost200()
    {
        WithRoot((root, _, _) =>
        {
            for (int i = 0; i < 230; i++)
            {
                Put(root, "w" + i.ToString("000"), "name=" + i + "\nseed=1\nplayed=" + new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i * 7 % 230).ToString("O"));
            }

            var catalog = new SaveCatalog(root);
            IReadOnlyList<SavedWorld> worlds = catalog.List();
            Assert.Equal(200, worlds.Count);
            for (int i = 0; i < worlds.Count; i++) Assert.Equal(229 - i, (int)(worlds[i].LastPlayedUtc - new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMinutes);

            SavedWorld oldest = worlds[^1];
            catalog.Touch(oldest);
            Assert.Equal(oldest.Directory, catalog.List()[0].Directory);
        });
    }

    [Test]
    public static void TouchKeepsForeignLines()
    {
        WithRoot((root, _, _) =>
        {
            Put(root, "w", "name=W\nmode=hard\nseed=9\nplayed=never\n");
            var catalog = new SaveCatalog(root);
            for (int i = 0; i < 3; i++) catalog.Touch(catalog.List().Single());
            string text = File.ReadAllText(Path.Combine(root, "w", "world.txt"));
            Assert.Equal(4, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.True(text.Contains("mode=hard", StringComparison.Ordinal));
            Assert.Equal(9UL, catalog.List().Single().Seed);
        });
    }

    [Test]
    public static void StorageErrors()
    {
        WithRoot((root, lines, log) =>
        {
            var files = new FaultyFileSystem();
            var catalog = new SaveCatalog(root, files: files, log: log);
            SavedWorld world = catalog.Create("A", 1);
            foreach (Exception error in new Exception[] { new IOException("test"), new UnauthorizedAccessException("test") })
            {
                files.WriteError = error;
                Assert.Throws<IOException>(() => catalog.Create("B", 1));
                catalog.Touch(world);
            }

            Assert.Equal(2, lines.Count("cannot be written"));
            Assert.Equal(world, catalog.List().Single());
            files.WriteError = null;
            files.UnreadablePart = "world.txt";
            Assert.Equal(0, catalog.List().Count);
        });

        foreach (string bad in new[] { "", "a/b.txt", "../world.txt" }) Assert.Throws<ArgumentException>(() => new SaveCatalog("x", bad));
        Assert.Throws<ArgumentException>(() => new SaveCatalog(" "));
    }
}
