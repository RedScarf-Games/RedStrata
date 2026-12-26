using System;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Storage;
using RedStrata.Testing;

namespace RedStrata.Storage.Tests;

public sealed class WorldDirectoryTests
{
    /// <summary>A world with more players than a small limit would allow keeps its table of records.</summary>
    [Test]
    public void ManifestHoldsManyGlobals()
    {
        var globals = new GlobalEntry[20_000];
        for (int i = 0; i < globals.Length; i++) globals[i] = new GlobalEntry("player_" + i.ToString("x16"), (ulong)i, 100);
        WorldManifest read = ManifestCodec.Decode(ManifestCodec.Encode(new WorldManifest(Guid.NewGuid(), 1, [], [], globals, [])));
        Assert.Equal(globals.Length, read.Globals.Length);
        Assert.Equal(globals[^1], read.Globals[^1]);
    }

    [Test]
    public void CommitAndReopenRestoresRegionsAndGlobals()
    {
        string root = TempWorld.NewRoot();
        Guid id;
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            id = world.WorldId;
            var snap = new WorldSnapshot();
            snap.SetRegion(new RegionPos(1, 2), TempWorld.Bytes("alpha"));
            snap.SetGlobal("seed", TempWorld.Bytes("42"));
            snap.SetHeader(TempWorld.Bytes("hdr"));
            snap.SetSchemaVersion(7, 3);
            long rev = world.Commit(snap).GetAwaiter().GetResult();
            Assert.Equal(1L, rev);
            Assert.Equal(1L, world.CommittedRevision);
        }

        using WorldDirectory reopened = WorldDirectory.Open(root);
        Assert.Equal(id, reopened.WorldId);
        Assert.Equal(1L, reopened.CommittedRevision);
        Assert.Equal(RegionLoadStatus.Loaded, reopened.TryReadRegion(new RegionPos(1, 2), out byte[]? r));
        Assert.Equal("alpha", TempWorld.Text(r));
        Assert.Equal(RegionLoadStatus.Loaded, reopened.TryReadGlobal("seed", out byte[]? g));
        Assert.Equal("42", TempWorld.Text(g));
        Assert.Equal(RegionLoadStatus.NotPresent, reopened.TryReadRegion(new RegionPos(9, 9), out _));
    }

    [Test]
    public void PartialSnapshotKeepsUntouchedRegions()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        var first = new WorldSnapshot();
        first.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("a"));
        first.SetRegion(new RegionPos(1, 0), TempWorld.Bytes("b"));
        world.Commit(first).GetAwaiter().GetResult();

        var second = new WorldSnapshot();
        second.SetRegion(new RegionPos(1, 0), TempWorld.Bytes("b2"));
        world.Commit(second).GetAwaiter().GetResult();

        Assert.Equal(RegionLoadStatus.Loaded, world.TryReadRegion(new RegionPos(0, 0), out byte[]? a));
        Assert.Equal("a", TempWorld.Text(a));
        Assert.Equal(RegionLoadStatus.Loaded, world.TryReadRegion(new RegionPos(1, 0), out byte[]? b));
        Assert.Equal("b2", TempWorld.Text(b));
    }

    [Test]
    public void RetiredRegionIsRemoved()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        world.Commit(TempWorld.RegionSnapshot(new RegionPos(4, 4), "x")).GetAwaiter().GetResult();
        var retire = new WorldSnapshot();
        retire.RetireRegion(new RegionPos(4, 4));
        world.Commit(retire).GetAwaiter().GetResult();
        Assert.Equal(RegionLoadStatus.NotPresent, world.TryReadRegion(new RegionPos(4, 4), out _));
    }

    [Test]
    public void LatestWinsMergesPendingSnapshots()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        world.Hold(true);
        var s1 = new WorldSnapshot();
        s1.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("old"));
        s1.SetRegion(new RegionPos(5, 5), TempWorld.Bytes("keep"));
        var s2 = new WorldSnapshot();
        s2.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("new"));
        s2.RetireRegion(new RegionPos(6, 6));
        var t1 = world.Commit(s1);
        var t2 = world.Commit(s2);
        world.Hold(false);

        long r1 = t1.GetAwaiter().GetResult();
        long r2 = t2.GetAwaiter().GetResult();
        Assert.Equal(r1, r2);
        Assert.Equal(RegionLoadStatus.Loaded, world.TryReadRegion(new RegionPos(0, 0), out byte[]? v));
        Assert.Equal("new", TempWorld.Text(v));
        Assert.Equal(RegionLoadStatus.Loaded, world.TryReadRegion(new RegionPos(5, 5), out byte[]? k));
        Assert.Equal("keep", TempWorld.Text(k));
    }

    [Test]
    public void IdenticalContentIsDeduplicated()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        world.Commit(TempWorld.RegionSnapshot(new RegionPos(0, 0), "same")).GetAwaiter().GetResult();
        world.Commit(TempWorld.RegionSnapshot(new RegionPos(0, 0), "same")).GetAwaiter().GetResult();
        world.Commit(TempWorld.RegionSnapshot(new RegionPos(1, 1), "same")).GetAwaiter().GetResult();
        string[] files = Directory.GetFiles(Path.Combine(root, "regions"), "*.rsr");
        Assert.Equal(2, files.Length);
    }

    [Test]
    public void CorruptRegionFailsWhileOthersLoad()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            var snap = new WorldSnapshot();
            snap.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("good-data"));
            snap.SetRegion(new RegionPos(1, 0), TempWorld.Bytes("bad-data"));
            world.Commit(snap).GetAwaiter().GetResult();
        }

        string victim = Directory.GetFiles(Path.Combine(root, "regions"), "r.1.0.*.rsr").Single();
        byte[] bytes = File.ReadAllBytes(victim);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(victim, bytes);

        using WorldDirectory reopened = WorldDirectory.Open(root);
        Assert.Equal(RegionLoadStatus.Failed, reopened.TryReadRegion(new RegionPos(1, 0), out byte[]? bad));
        Assert.Null(bad);
        Assert.Equal(RegionLoadStatus.Loaded, reopened.TryReadRegion(new RegionPos(0, 0), out byte[]? good));
        Assert.Equal("good-data", TempWorld.Text(good));
    }

    [Test]
    public void ReadRegionReportsCorruptAndNotPresentDistinctly()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            var snap = new WorldSnapshot();
            snap.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("alpha"));
            world.Commit(snap).GetAwaiter().GetResult();
        }

        string victim = Directory.GetFiles(Path.Combine(root, "regions"), "r.0.0.*.rsr").Single();
        byte[] bytes = File.ReadAllBytes(victim);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(victim, bytes);

        using WorldDirectory reopened = WorldDirectory.Open(root);
        Assert.Equal(RegionReadStatus.Corrupt, reopened.ReadRegion(new RegionPos(0, 0), out byte[]? payload));
        Assert.Null(payload);
        Assert.Equal(RegionReadStatus.NotPresent, reopened.ReadRegion(new RegionPos(9, 9), out byte[]? none));
        Assert.Null(none);
    }

    [Test]
    public void ReadRegionReportsIoErrorForTransientFailure()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            var snap = new WorldSnapshot();
            snap.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("alpha"));
            world.Commit(snap).GetAwaiter().GetResult();
        }

        string victim = Directory.GetFiles(Path.Combine(root, "regions"), "r.0.0.*.rsr").Single();
        using WorldDirectory reopened = WorldDirectory.Open(new FlakyFileSystem(new PhysicalFileSystem(), ".rsr", failReads: 1), root);
        Assert.Equal(RegionReadStatus.IoError, reopened.ReadRegion(new RegionPos(0, 0), out byte[]? payload));
        Assert.Null(payload);
        Assert.Equal(RegionReadStatus.Ok, reopened.ReadRegion(new RegionPos(0, 0), out byte[]? retried));
        Assert.Equal("alpha", TempWorld.Text(retried));
        Assert.Equal(RegionLoadStatus.Loaded, reopened.TryReadRegion(new RegionPos(0, 0), out _));
    }

    [Test]
    public void CorruptManifestIsRejected()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            world.Commit(TempWorld.RegionSnapshot(new RegionPos(0, 0), "m")).GetAwaiter().GetResult();
        }

        string manifest = Path.Combine(root, "manifest.rsm");
        byte[] bytes = File.ReadAllBytes(manifest);
        bytes[bytes.Length - 1] ^= 0x01;
        File.WriteAllBytes(manifest, bytes);

        Assert.Throws<StorageCorruptException>(() => WorldDirectory.Open(root).Dispose());
    }

    [Test]
    public void LockPreventsDoubleOpen()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory first = WorldDirectory.Open(root);
        Assert.Throws<WorldLockedException>(() => WorldDirectory.Open(root).Dispose());
    }

    [Test]
    public void WaitForCommitReturnsAfterRevisionPublished()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        long rev = world.Commit(TempWorld.RegionSnapshot(new RegionPos(0, 0), "w")).GetAwaiter().GetResult();
        Assert.True(world.WaitForCommit(rev, 5000), "already-committed revision should return true");
        Assert.False(world.WaitForCommit(rev + 100, 50), "future revision should time out");
    }

    [Test]
    public void CommittedEventFiresWithRevision()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        long seen = -1;
        using var fired = new System.Threading.ManualResetEventSlim(false);
        world.Committed += (_, e) => { seen = e.Revision; fired.Set(); };
        long rev = world.Commit(TempWorld.RegionSnapshot(new RegionPos(0, 0), "e")).GetAwaiter().GetResult();
        Assert.True(fired.Wait(5000), "Committed event should be raised");
        Assert.Equal(rev, seen);
    }

    [Test]
    public void NegativeRegionCoordinatesRoundTrip()
    {
        string root = TempWorld.NewRoot();
        using (WorldDirectory world = WorldDirectory.Open(root))
        {
            var snap = new WorldSnapshot();
            snap.SetRegion(new RegionPos(-3, -7), TempWorld.Bytes("neg"));
            snap.SetRegion(new RegionPos(int.MinValue, int.MaxValue), TempWorld.Bytes("extreme"));
            world.Commit(snap).GetAwaiter().GetResult();
        }

        using WorldDirectory reopened = WorldDirectory.Open(root);
        Assert.Equal(RegionLoadStatus.Loaded, reopened.TryReadRegion(new RegionPos(-3, -7), out byte[]? n));
        Assert.Equal("neg", TempWorld.Text(n));
        Assert.Equal(RegionLoadStatus.Loaded, reopened.TryReadRegion(new RegionPos(int.MinValue, int.MaxValue), out byte[]? x));
        Assert.Equal("extreme", TempWorld.Text(x));
        Assert.True(Directory.GetFiles(Path.Combine(root, "regions"), "r.-3.-7.*.rsr").Length == 1, "file name uses signed coords");
    }
}
