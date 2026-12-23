using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Storage;
using RedStrata.Testing;

namespace RedStrata.Storage.Tests;

public sealed class StreamerTests
{
    [Test]
    public void StreamerServesNearestRegionFirst()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        var snap = new WorldSnapshot();
        snap.SetRegion(new RegionPos(0, 0), TempWorld.Bytes("near"));
        snap.SetRegion(new RegionPos(10, 10), TempWorld.Bytes("far"));
        world.Commit(snap).GetAwaiter().GetResult();

        using var streamer = new RegionStreamer(world, ioThreads: 1, maxOutstanding: 16);
        streamer.Hold(true);
        streamer.Focus = new RegionPos(0, 0);
        Assert.True(streamer.TryRequest(new RegionPos(10, 10), out _));
        Assert.True(streamer.TryRequest(new RegionPos(0, 0), out _));
        streamer.Hold(false);

        // Single IO thread, so completions are appended in service order.
        Assert.True(streamer.WaitForCompleted(2, timeoutMs: 10000), "both loads should complete");
        var results = new List<RegionStreamResult>();
        streamer.DrainCompleted(results);
        Assert.Equal(2, results.Count);
        Assert.Equal(new RegionPos(0, 0), results[0].Pos);
        Assert.Equal(RegionLoadStatus.Loaded, results[0].Status);
        Assert.Equal("near", TempWorld.Text(results[0].Payload));
    }

    [Test]
    public void CancelledRequestIsNotDelivered()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        world.Commit(TempWorld.RegionSnapshot(new RegionPos(1, 1), "c")).GetAwaiter().GetResult();

        using var streamer = new RegionStreamer(world, ioThreads: 1, maxOutstanding: 4);
        streamer.Hold(true);
        Assert.True(streamer.TryRequest(new RegionPos(1, 1), out RegionTicket ticket));
        Assert.True(streamer.Cancel(ticket));
        streamer.Hold(false);

        // Disposing joins the worker, so the cancelled entry has been fully processed (or skipped) before draining.
        streamer.Dispose();

        var results = new List<RegionStreamResult>();
        streamer.DrainCompleted(results);
        Assert.Equal(0, results.Count);
        Assert.Equal(0, streamer.Outstanding);
    }

    [Test]
    public void OutstandingLimitIsEnforced()
    {
        string root = TempWorld.NewRoot();
        using WorldDirectory world = WorldDirectory.Open(root);
        using var streamer = new RegionStreamer(world, ioThreads: 1, maxOutstanding: 2);
        streamer.Hold(true);
        Assert.True(streamer.TryRequest(new RegionPos(0, 0), out _));
        Assert.True(streamer.TryRequest(new RegionPos(0, 1), out _));
        Assert.False(streamer.TryRequest(new RegionPos(0, 2), out _), "third request should be refused");
        streamer.Hold(false);
    }
}

public sealed class SectionTests
{
    [Test]
    public void SectionRoundTrip()
    {
        var writer = new SectionWriter();
        writer.Add(5, 2, TempWorld.Bytes("five"));
        writer.Add(1, 1, TempWorld.Bytes("one"));
        byte[] blob = writer.Build();

        Section[] parsed = SectionReader.Parse(blob);
        Assert.Equal(2, parsed.Length);
        Assert.Equal((ushort)1, parsed[0].Id);
        Assert.Equal("one", TempWorld.Text(parsed[0].Payload));
        Assert.Equal((ushort)2, parsed[1].Version);
        Assert.Equal("five", TempWorld.Text(parsed[1].Payload));
    }

    [Test]
    public void SectionCrcFailureIsCorrupt()
    {
        var writer = new SectionWriter();
        writer.Add(3, 1, TempWorld.Bytes("payload"));
        byte[] blob = writer.Build();
        blob[blob.Length - 6] ^= 0x40;
        Assert.Throws<StorageCorruptException>(() => SectionReader.Parse(blob));
    }

    [Test]
    public void UnchangedSectionCopies()
    {
        var first = new SectionWriter();
        first.Add(9, 4, TempWorld.Bytes("keep"));
        Section[] old = SectionReader.Parse(first.Build());

        var second = new SectionWriter();
        second.Copy(old[0]);
        Section[] copied = SectionReader.Parse(second.Build());
        Assert.Equal("keep", TempWorld.Text(copied[0].Payload));
        Assert.Equal((ushort)4, copied[0].Version);
    }

    [Test]
    public void MigrationChainAppliesUntilCurrent()
    {
        var registry = new MigrationRegistry();
        registry.Register(7, 1, from => TempWorld.Bytes(TempWorld.Text(from.ToArray()) + "+v2"));
        registry.Register(7, 2, from => TempWorld.Bytes(TempWorld.Text(from.ToArray()) + "+v3"));
        byte[] result = registry.Upgrade(7, 1, 3, TempWorld.Bytes("data"));
        Assert.Equal("data+v2+v3", TempWorld.Text(result));
    }

    [Test]
    public void MigrationMissingStepThrows()
    {
        var registry = new MigrationRegistry();
        registry.Register(7, 1, from => from.ToArray());
        Assert.Throws<InvalidOperationException>(() => registry.Upgrade(7, 1, 3, TempWorld.Bytes("x")));
    }

    [Test]
    public void SchemaTableTracksVersions()
    {
        var table = new SchemaTable();
        table.Set(4, 2);
        Assert.True(table.TryGetVersion(4, out ushort v));
        Assert.Equal((ushort)2, v);
        Assert.False(table.TryGetVersion(5, out _));
        Assert.Equal(1, table.ToEntries().Length);
    }
}
