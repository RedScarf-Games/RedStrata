using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Storage;
using RedStrata.Testing;

namespace RedStrata.Storage.Tests;

/// <summary>Copies of a world, and going back to one.</summary>
public sealed class BackupTests
{
    private static readonly RegionPos Home = new(0, 0);
    private static readonly RegionPos Far = new(2, -2);

    [Test]
    public void AWorldGoesBackToACopyAndForwardAgain()
    {
        string root = TempWorld.NewRoot();
        var progress = new List<double>();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "one");
            string dir = world.Backup(automatic: true, progress.Add);
            Assert.True(File.Exists(Path.Combine(dir, "manifest.rsm")));
            Commit(world, "two");
            Assert.Throws<WorldLockedException>(() => WorldDirectory.Restore(new PhysicalFileSystem(), root, Path.GetFileName(dir)));
        }

        Assert.Equal(1.0, progress[^1]);
        Assert.SequenceEqual(progress.Order().ToArray(), progress.ToArray());
        List<WorldBackup> copies = WorldDirectory.Backups(new PhysicalFileSystem(), root);
        Assert.Equal(1, copies.Count);
        Assert.True(copies[0].Automatic && copies[0].Bytes > 0);

        Assert.Equal(0, WorldDirectory.Restore(new PhysicalFileSystem(), root, copies[0].Name));
        Assert.Equal("one", State(root));
        copies = WorldDirectory.Backups(new PhysicalFileSystem(), root);
        Assert.Equal(2, copies.Count, "the state before is a copy too");
        WorldDirectory.Restore(new PhysicalFileSystem(), root, copies[1].Name);
        Assert.Equal("two", State(root));
        Assert.Equal(0, Directory.GetFiles(Path.Combine(root, "regions")).Length - 2, "files of the other state stayed");
    }

    [Test]
    public void OnlyTheNewestAutomaticCopiesStay()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        Commit(world, "manual");
        string manual = world.Backup();
        string unfinished = Path.Combine(root, "backups", "20200101-000000-000.auto");
        Directory.CreateDirectory(Path.Combine(unfinished, "regions"));
        File.WriteAllText(Path.Combine(unfinished, "regions", "r.0.0.0000000000000000.rsr"), "half");
        Assert.Equal(1, WorldDirectory.Backups(new PhysicalFileSystem(), root).Count, "an unfinished copy counts");
        var made = new List<string>();
        for (int i = 0; i < 4; i++) made.Add(Path.GetFileName(world.Backup(automatic: true)));
        string[] left = WorldDirectory.Backups(new PhysicalFileSystem(), root).Select(b => b.Name).ToArray();
        Assert.SequenceEqual(new[] { Path.GetFileName(manual), made[2], made[3] }, left);
        Assert.Equal(0, Directory.GetFiles(unfinished, "*", SearchOption.AllDirectories).Length);
    }

    [Test]
    public void WithoutSpaceNothingIsCopiedAndTheErrorSaysHowMuch()
    {
        string root = TempWorld.NewRoot();
        var files = new StoppingFileSystem(new PhysicalFileSystem()) { Free = 2_500_000 };
        using (WorldDirectory world = WorldDirectory.Open(files, root))
        {
            var snap = new WorldSnapshot();
            snap.SetRegion(Home, new byte[3_000_000]);
            world.Commit(snap).GetAwaiter().GetResult();
            IOException error = Assert.Throws<IOException>(() => world.Backup());
            Assert.True(error.Message.Contains("4.0 MB", StringComparison.Ordinal) && error.Message.Contains("2.5 MB", StringComparison.Ordinal), error.Message);
            Assert.Equal(0, Directory.GetDirectories(Path.Combine(root, "backups")).Length);
            files.Free = 5_000_000;
            world.Backup();
        }

        string name = WorldDirectory.Backups(files, root)[0].Name;
        files.Free = 3_000_000;
        Assert.Throws<IOException>(() => WorldDirectory.Restore(files, root, name));
        Assert.Equal(1, WorldDirectory.Backups(files, root).Count);
    }

    [Test]
    public void AStopAtAnyWriteOfARestoreLeavesOneOfTheTwoStates()
    {
        for (int allowed = 0; ; allowed++)
        {
            string root = TempWorld.NewRoot();
            using (WorldDirectory world = WorldDirectory.Open(root))
            {
                Commit(world, "one");
                world.Backup();
                Commit(world, "two");
                Commit(world, "three");
            }

            var files = new StoppingFileSystem(new PhysicalFileSystem());
            files.StopAfter(allowed);
            string name = WorldDirectory.Backups(files, root)[0].Name;
            bool done = false;
            try
            {
                WorldDirectory.Restore(files, root, name);
                done = true;
            }
            catch (IOException)
            {
            }

            string state = State(root);
            Assert.True(done ? state == "one" : state is "one" or "three", state);
            WorldDirectory.Restore(new PhysicalFileSystem(), root, name);
            Assert.Equal("one", State(root));
            if (!files.Stopped) break;
            Assert.True(allowed < 100);
        }
    }

    [Test]
    public void WrongAndDamagedCopies()
    {
        string root = TempWorld.NewRoot();
        string name;
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "one");
            name = Path.GetFileName(world.Backup());
            Commit(world, "two");
            Commit(world, "three"); // now the files of the first are in the copy only
        }

        var files = new PhysicalFileSystem();
        foreach (string wrong in new[] { "..", ".", "nothing", "../backups/" + name, Path.Combine(root, "backups", name) })
        {
            Assert.Throws<DirectoryNotFoundException>(() => WorldDirectory.Restore(files, root, wrong));
        }

        // A damaged region is restored as it is; the others are worth it.
        string region = Directory.GetFiles(Path.Combine(root, "backups", name, "regions"), "r.2.*")[0];
        File.WriteAllBytes(region, [1, 2, 3]);
        Assert.Equal(1, WorldDirectory.Restore(files, root, name));
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Assert.Equal(RegionReadStatus.Ok, world.ReadRegion(Home, out _));
            Assert.Equal(RegionReadStatus.Corrupt, world.ReadRegion(Far, out _));
            world.Backup(); // and it can be copied again
        }

        string manifest = Path.Combine(root, "backups", name, "manifest.rsm");
        File.WriteAllBytes(manifest, File.ReadAllBytes(manifest)[..20]);
        Assert.Throws<StorageCorruptException>(() => WorldDirectory.Restore(files, root, name));

        string other = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(other))
        {
            Commit(world, "other");
            string foreign = world.Backup();
            Directory.Move(foreign, Path.Combine(root, "backups", "foreign"));
        }

        Assert.Throws<StorageCorruptException>(() => WorldDirectory.Restore(files, root, "foreign"));
    }

    /// <summary>Going back never drops the state before it without a copy.</summary>
    [Test]
    public void TheStateBeforeARestoreIsKeptOrTheRestoreRefused()
    {
        string root = TempWorld.NewRoot();
        string name;
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "one");
            name = Path.GetFileName(world.Backup());
            Commit(world, "two");
            Commit(world, "three");
        }

        string manifest = Path.Combine(root, "manifest.rsm");
        byte[] good = File.ReadAllBytes(manifest);
        var files = new StoppingFileSystem(new PhysicalFileSystem()) { Locked = "manifest.rsm" };
        Assert.Throws<IOException>(() => WorldDirectory.Restore(files, root, name));
        files.Locked = null;

        byte[] newer = ManifestCodec.Encode(ManifestCodec.Decode(good) with { Format = WorldDirectory.CurrentFormat + 1 });
        File.WriteAllBytes(manifest, newer);
        Assert.Throws<StorageVersionException>(() => WorldDirectory.Restore(files, root, name));
        Assert.SequenceEqual(newer, File.ReadAllBytes(manifest));
        Assert.Equal(1, WorldDirectory.Backups(files, root).Count);

        File.WriteAllBytes(manifest, good[..20]);
        WorldDirectory.Restore(files, root, name);
        Assert.Equal("one", State(root));
        WorldDirectory.Restore(files, root, WorldDirectory.Backups(files, root)[1].Name);
        Assert.Equal("two", State(root), "the state of the previous manifest was not copied");
    }

    [Test]
    public void ADamagedCopyDoesNotReplaceAGoodFile()
    {
        string root = TempWorld.NewRoot();
        string name;
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "one");
            name = Path.GetFileName(world.Backup());
        }

        string[] copies = Directory.GetFiles(Path.Combine(root, "backups", name, "regions"));
        File.WriteAllBytes(copies[0], [1, 2, 3]);
        File.Delete(copies[1]);
        Assert.Equal(0, WorldDirectory.Restore(new PhysicalFileSystem(), root, name));
        Assert.Equal("one", State(root));
    }

    /// <summary>A save of the old format would be upgraded again, with the content the game has by then, so nothing falls back to it.</summary>
    [Test]
    public void RaisingTheFormatForgetsTheGenerationBefore()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "one");
        }

        string manifest = Path.Combine(root, "manifest.rsm");
        File.WriteAllBytes(manifest, ManifestCodec.Encode(ManifestCodec.Decode(File.ReadAllBytes(manifest)) with { Format = 1 }));
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "two");
            Assert.Equal((ushort)1, world.Format, "a normal commit keeps the format");
            Assert.True(File.Exists(Path.Combine(root, "manifest.prev.rsm")));
            var snap = new WorldSnapshot();
            snap.RequireFormat(WorldDirectory.CurrentFormat);
            world.Commit(snap).GetAwaiter().GetResult();
            Assert.Equal(WorldDirectory.CurrentFormat, world.Format);
            Assert.False(File.Exists(Path.Combine(root, "manifest.prev.rsm")));
        }

        // One that could not be deleted goes at the next open.
        string previous = Path.Combine(root, "manifest.prev.rsm");
        File.WriteAllBytes(previous, ManifestCodec.Encode(ManifestCodec.Decode(File.ReadAllBytes(manifest)) with { Format = 1 }));
        Assert.Equal("two", State(root));
        Assert.False(File.Exists(previous));
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Assert.Equal(WorldDirectory.CurrentFormat, world.Format);
            Assert.Equal(0, world.QuarantinedFiles);
        }
    }

    /// <summary>The commit that raises the format fails while the older manifest cannot go, and changes nothing. The next one works.</summary>
    [Test]
    public void TheFormatWaitsForTheGenerationBeforeToGo()
    {
        string root = TempWorld.NewRoot();
        string manifest = Path.Combine(root, "manifest.rsm");
        string previous = Path.Combine(root, "manifest.prev.rsm");
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            Commit(world, "one");
            Commit(world, "two");
        }

        var files = new StoppingFileSystem(new PhysicalFileSystem()) { Undeletable = "manifest.prev.rsm" };
        using (WorldDirectory world = WorldDirectory.Open(files, root))
        {
            Assert.True(world.Format < WorldDirectory.CurrentFormat);
            ushort format = world.Format;
            byte[] before = File.ReadAllBytes(manifest);
            var snap = new WorldSnapshot();
            snap.SetRegion(Home, TempWorld.Bytes("three"));
            snap.SetRegion(Far, TempWorld.Bytes("three"));
            snap.SetGlobal("world", TempWorld.Bytes("three"));
            snap.RequireFormat(WorldDirectory.CurrentFormat);
            Assert.Throws<IOException>(() => world.Commit(snap).GetAwaiter().GetResult());
            Assert.Equal(format, world.Format);
            Assert.SequenceEqual(before, File.ReadAllBytes(manifest));
            Assert.Equal(RegionReadStatus.Ok, world.ReadRegion(Home, out byte[]? home));
            Assert.Equal("two", TempWorld.Text(home));

            // A commit that needs no new format is not held up.
            Commit(world, "still two");
            Assert.True(File.Exists(previous));

            files.Undeletable = null;
            world.Commit(snap).GetAwaiter().GetResult();
            Assert.Equal(WorldDirectory.CurrentFormat, world.Format);
            Assert.False(File.Exists(previous));
        }

        Assert.Equal("three", State(root));
    }

    private static void Commit(WorldDirectory world, string text)
    {
        var snap = new WorldSnapshot();
        snap.SetRegion(Home, TempWorld.Bytes(text));
        snap.SetRegion(Far, TempWorld.Bytes(text));
        snap.SetGlobal("world", TempWorld.Bytes(text));
        world.Commit(snap).GetAwaiter().GetResult();
    }

    /// <summary>The text that all files of the world hold.</summary>
    private static string State(string root)
    {
        using WorldDirectory world = WorldDirectory.Open(root);
        Assert.False(world.UsedPreviousManifest);
        Assert.Equal(RegionReadStatus.Ok, world.ReadRegion(Home, out byte[]? home));
        Assert.Equal(RegionReadStatus.Ok, world.ReadRegion(Far, out byte[]? far));
        Assert.Equal(RegionReadStatus.Ok, world.ReadGlobal("world", out byte[]? global));
        string text = TempWorld.Text(home);
        Assert.Equal(text, TempWorld.Text(far));
        Assert.Equal(text, TempWorld.Text(global));
        return text;
    }
}
