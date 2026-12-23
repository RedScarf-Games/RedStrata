using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Storage;
using RedStrata.Testing;

namespace RedStrata.Storage.Tests;

/// <summary>A lost or damaged manifest must never cost the files of the world.</summary>
public sealed class WorldRecoveryTests
{
    private static readonly RegionPos Home = new(0, 0);
    private static readonly RegionPos Far = new(-3, 7);

    [Test]
    public void AWorldWithoutItsManifestIsRefusedAndKept()
    {
        foreach (bool region in new[] { true, false })
        {
            string root = TempWorld.NewRoot();
            using (WorldDirectory world = WorldDirectory.Open(root))
            {
                var snap = new WorldSnapshot();
                if (region) snap.SetRegion(Home, TempWorld.Bytes("house"));
                else snap.SetGlobal("player", TempWorld.Bytes("me"));
                world.Commit(snap).GetAwaiter().GetResult();
            }

            File.Delete(Path.Combine(root, "manifest.rsm"));
            Dictionary<string, string> before = Contents(root);
            StorageCorruptException error = Assert.Throws<StorageCorruptException>(() => WorldDirectory.Open(root).Dispose());
            Assert.True(error.Message.Contains("manifest.rsm", StringComparison.Ordinal), error.Message);
            Same(before, Contents(root));
        }
    }

    [Test]
    public void AnEmptyFolderIsANewWorld()
    {
        string root = TempWorld.NewRoot();
        WorldDirectory.Open(root).Dispose();
        File.Delete(Path.Combine(root, "manifest.rsm"));
        using WorldDirectory world = WorldDirectory.Open(root);
        Assert.Equal(0L, world.CommittedRevision);
        Assert.False(world.UsedPreviousManifest);
    }

    [Test]
    public void AMissingOrDamagedManifestFallsBackToThePreviousOne()
    {
        foreach (string damage in new[] { "missing", "cut", "flipped", "empty" })
        {
            string root = TwoGenerations(out Guid id);
            string lost = Directory.GetFiles(Path.Combine(root, "regions"), "r.0.0.*.rsr").Single(f => Reads(f, "new"));
            byte[]? broken = Damage(Path.Combine(root, "manifest.rsm"), damage);

            using (WorldDirectory world = WorldDirectory.Open(root))
            {
                Assert.True(world.UsedPreviousManifest, damage);
                Assert.Equal(id, world.WorldId);
                Assert.Equal(1L, world.CommittedRevision);
                Assert.Equal("old", Read(world, Home));
                Assert.Equal("far", Read(world, Far));

                // What only the lost manifest named is put aside, not deleted.
                Assert.False(File.Exists(lost));
                Assert.True(Reads(Path.Combine(root, "quarantine", Path.GetFileName(lost)), "new"));
                string[] manifests = Directory.GetFiles(Path.Combine(root, "quarantine"), "*.rsm");
                Assert.Equal(broken is null ? 0 : 1, manifests.Length, damage);
                if (broken is not null) Assert.SequenceEqual(broken, File.ReadAllBytes(manifests[0]));

                world.Commit(TempWorld.RegionSnapshot(Home, "next")).GetAwaiter().GetResult();
            }

            using WorldDirectory again = WorldDirectory.Open(root);
            Assert.False(again.UsedPreviousManifest);
            Assert.Equal("next", Read(again, Home));
        }
    }

    [Test]
    public void AnIncompletePreviousGenerationIsRefused()
    {
        string root = TwoGenerations(out _);
        File.Delete(Path.Combine(root, "manifest.rsm"));
        File.Delete(Directory.GetFiles(Path.Combine(root, "regions"), "r.0.0.*.rsr").Single(f => Reads(f, "old")));
        Dictionary<string, string> before = Contents(root);
        Assert.Throws<StorageCorruptException>(() => WorldDirectory.Open(root).Dispose());
        Same(before, Contents(root));
    }

    [Test]
    public void AStateWithoutRegionsIsNoGenerationToFallBackTo()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            var identity = new WorldSnapshot();
            identity.SetGlobal("identity", TempWorld.Bytes("seed"));
            world.Commit(identity).GetAwaiter().GetResult();
            world.Commit(TempWorld.RegionSnapshot(Home, "all the work")).GetAwaiter().GetResult();
        }

        File.WriteAllBytes(Path.Combine(root, "manifest.rsm"), [1, 2, 3]);
        Dictionary<string, string> before = Contents(root);
        Assert.Throws<StorageCorruptException>(() => WorldDirectory.Open(root).Dispose());
        Same(before, Contents(root));
    }

    [Test]
    public void ANewerManifestIsRefusedWithoutFallingBack()
    {
        foreach (bool envelope in new[] { true, false })
        {
            string root = TwoGenerations(out _);
            string path = Path.Combine(root, "manifest.rsm");
            byte[] bytes = File.ReadAllBytes(path);
            if (envelope) bytes[4]++;
            else bytes[Envelope.HeaderSize] = (byte)(WorldDirectory.CurrentFormat + 1);
            uint crc = Crc32C.Compute(bytes.AsSpan(0, bytes.Length - 4));
            BitConverter.TryWriteBytes(bytes.AsSpan(bytes.Length - 4), crc);
            File.WriteAllBytes(path, bytes);
            Dictionary<string, string> before = Contents(root);
            Assert.Throws<StorageVersionException>(() => WorldDirectory.Open(root).Dispose());
            Same(before, Contents(root));
        }
    }

    [Test]
    public void AManifestThatCannotBeReadRightNowIsNotReplaced()
    {
        foreach (string marker in new[] { "manifest.rsm", "manifest.prev.rsm" })
        {
            string root = TwoGenerations(out _);
            if (marker == "manifest.prev.rsm") File.Delete(Path.Combine(root, "manifest.rsm"));
            Dictionary<string, string> before = Contents(root);
            var files = new FlakyFileSystem(new PhysicalFileSystem(), marker, failReads: 1);
            Assert.Throws<IOException>(() => WorldDirectory.Open(files, root).Dispose());
            Same(before, Contents(root));
        }
    }

    [Test]
    public void UnknownFilesArePutAsideOnOpen()
    {
        string root = TwoGenerations(out _);
        File.WriteAllBytes(Path.Combine(root, "regions", "r.9.9.0000000000000001.rsr"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "globals", "player.0000000000000001.rsg"), [4, 5]);
        File.WriteAllBytes(Path.Combine(root, "regions", "r.9.9.0000000000000001.rsr.tmp-1"), [6]);
        File.WriteAllText(Path.Combine(root, "regions", "notes.txt"), "mine");

        using WorldDirectory world = WorldDirectory.Open(root);
        Assert.Equal(2, world.QuarantinedFiles);
        Assert.Equal(2, Files(root, "regions").Count(f => f.StartsWith("r.0.0.", StringComparison.Ordinal)));
        Assert.SequenceEqual(new[] { "player.0000000000000001.rsg", "r.9.9.0000000000000001.rsr" }, Files(root, "quarantine"));
        Assert.SequenceEqual(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(root, "quarantine", "r.9.9.0000000000000001.rsr")));
        Assert.False(Files(root, "regions").Any(f => f.Contains(".tmp-", StringComparison.Ordinal)));
        Assert.True(File.Exists(Path.Combine(root, "regions", "notes.txt")));
        Assert.Equal("new", Read(world, Home));
    }

    [Test]
    public void QuarantineIsBounded()
    {
        string root = TempWorld.NewRoot();
        WorldDirectory.Open(root).Dispose();
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < 6; i++)
            {
                string path = Path.Combine(root, "regions", $"r.{round}.{i}.0000000000000001.rsr");
                File.WriteAllBytes(path, new byte[100]);
                File.SetLastWriteTimeUtc(path, new DateTime(2030 + round, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
            }

            // By count, then by size: 4 files, then 2 of 100 bytes.
            bool byCount = round < 2;
            WorldDirectory.Open(new PhysicalFileSystem(), root, null, byCount ? 1000 : 250, 4).Dispose();
            Assert.Equal(0, Files(root, "regions").Length);
            string[] kept = Files(root, "quarantine");
            Assert.Equal(byCount ? 4 : 2, kept.Length);
            Assert.True(kept.Contains($"r.{round}.5.0000000000000001.rsr"), "the newest stay");
        }
    }

    [Test]
    public void OnlyTwoGenerationsStayOnDisk()
    {
        string root = TempWorld.NewRoot();
        var files = new FlakyFileSystem(new PhysicalFileSystem(), Path.DirectorySeparatorChar + "manifest.rsm", failWrites: 0);
        using WorldDirectory world = WorldDirectory.Open(files, root);
        for (int i = 0; i < 12; i++)
        {
            var snap = new WorldSnapshot();
            snap.SetRegion(Home, TempWorld.Bytes("home " + i));
            snap.SetGlobal("player", TempWorld.Bytes("player " + i));
            if (i == 0) snap.SetRegion(Far, TempWorld.Bytes("far"));
            if (i == 6)
            {
                files.FailNextWrites(1);
                Assert.Throws<IOException>(() => world.Commit(snap).GetAwaiter().GetResult());
                continue;
            }

            world.Commit(snap).GetAwaiter().GetResult();
            int generations = i == 0 ? 1 : 2;
            Assert.Equal(generations + 1, Files(root, "regions").Length, "commit " + i);
            Assert.Equal(generations, Files(root, "globals").Length, "commit " + i);
        }

        Assert.False(Directory.Exists(Path.Combine(root, "quarantine")));
    }

    [Test]
    public void AnOldFileIsCheckedBeforeItIsUsedAgain()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        world.Commit(TempWorld.RegionSnapshot(Home, "a")).GetAwaiter().GetResult();
        string file = Path.Combine(root, "regions", Files(root, "regions")[0]);
        world.Commit(TempWorld.RegionSnapshot(Home, "b")).GetAwaiter().GetResult();
        File.WriteAllBytes(file, [1]);
        world.Commit(TempWorld.RegionSnapshot(Home, "a")).GetAwaiter().GetResult();
        Assert.Equal("a", Read(world, Home));
    }

    [Test]
    public void AStopAtAnyWriteLeavesTheOldOrTheNewState()
    {
        for (int allowed = 0; ; allowed++)
        {
            string root = TempWorld.NewRoot();
            bool committed = false;
            var files = new StoppingFileSystem(new PhysicalFileSystem());
            using (WorldDirectory world = WorldDirectory.Open(files, root))
            {
                for (int i = 0; i < 3; i++) world.Commit(State(i)).GetAwaiter().GetResult();
                files.StopAfter(allowed);
                try
                {
                    world.Commit(State(3)).GetAwaiter().GetResult();
                    committed = true;
                }
                catch (IOException)
                {
                }
            }

            foreach (bool loseManifest in new[] { false, true })
            {
                if (loseManifest) File.Delete(Path.Combine(root, "manifest.rsm"));
                using WorldDirectory world = WorldDirectory.Open(root);
                string home = Read(world, Home);
                Assert.True(home is "home 1" or "home 2" or "home 3", home);
                Assert.Equal(home.Replace("home", "far", StringComparison.Ordinal), Read(world, Far));
                if (!loseManifest) Assert.Equal(committed ? "home 3" : "home 2", home);
            }

            if (!files.Stopped) break;
            Assert.True(allowed < 100);
        }
    }

    private static WorldSnapshot State(int i)
    {
        var snap = new WorldSnapshot();
        snap.SetRegion(Home, TempWorld.Bytes("home " + i));
        snap.SetRegion(Far, TempWorld.Bytes("far " + i));
        return snap;
    }

    private static string TwoGenerations(out Guid id)
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        id = world.WorldId;
        WorldSnapshot first = TempWorld.RegionSnapshot(Home, "old");
        first.SetRegion(Far, TempWorld.Bytes("far"));
        world.Commit(first).GetAwaiter().GetResult();
        world.Commit(TempWorld.RegionSnapshot(Home, "new")).GetAwaiter().GetResult();
        return root;
    }

    private static byte[]? Damage(string path, string how)
    {
        byte[] bytes = File.ReadAllBytes(path);
        File.Delete(path);
        if (how == "missing") return null;
        if (how == "cut") bytes = bytes[..(bytes.Length / 2)];
        else if (how == "empty") bytes = [];
        else bytes[bytes.Length / 2] ^= 0x10;
        File.WriteAllBytes(path, bytes);
        return bytes;
    }

    private static string Read(WorldDirectory world, RegionPos pos)
    {
        Assert.Equal(RegionReadStatus.Ok, world.ReadRegion(pos, out byte[]? payload));
        return TempWorld.Text(payload);
    }

    private static bool Reads(string file, string text) =>
        TempWorld.Text(Envelope.Unwrap("RSRG"u8, File.ReadAllBytes(file))) == text;

    private static string[] Files(string root, string folder)
    {
        string[] names = Directory.GetFiles(Path.Combine(root, folder)).Select(f => Path.GetFileName(f)!).ToArray();
        Array.Sort(names, StringComparer.Ordinal);
        return names;
    }

    private static Dictionary<string, string> Contents(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f)));

    private static void Same(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        Assert.Equal(before.Count, after.Count);
        foreach ((string file, string bytes) in before) Assert.Equal(bytes, after[file], file);
    }
}
