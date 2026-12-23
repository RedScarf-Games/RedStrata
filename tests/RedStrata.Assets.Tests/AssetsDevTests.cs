using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Pipeline.Dev;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>Tests for <see cref="DevAssetSource"/> and <see cref="AssetWatcher"/>.</summary>
public sealed class AssetsDevTests
{
    private const string Json1 = "{\"v\": 1}";
    private const string Json2 = "{\"v\": 2, \"extra\": true}";

    [Test]
    public void ConstructionIndexesButDoesNotCookUntilFirstOpen()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("data/a.json", Json1);
        AssetCooker cooker = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs);
        using var src = new DevAssetSource(tree.Root, cooker, 10);

        Assert.Equal(1, src.IndexedCount);
        Assert.Equal("dev", src.Name);
        Assert.Equal(10, src.Priority);

        // Change the file after construction: the first open must see the new content, proving no earlier cook happened.
        tree.Write("data/a.json", Json2);
        AssetId id = AssetId.FromPath("data/a.json");
        Assert.True(src.TryFind(id, out AssetInfo? info), "asset should be found");
        byte[] expected = cooker.CookFile(tree.Root, "data/a.json").Data;
        Assert.SequenceEqual(expected, src.Read(info!, out _).ToArray());
    }

    [Test]
    public void RepeatedTryFindReturnsSameCachedInfo()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("data/a.json", Json1);
        using var src = new DevAssetSource(tree.Root, AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs), 0);
        AssetId id = AssetId.FromPath("data/a.json");

        Assert.True(src.TryFind(id, out AssetInfo? first));
        Assert.True(src.TryFind(id, out AssetInfo? second));
        Assert.True(ReferenceEquals(first, second), "second open should reuse the cooked slot");
        Assert.False(src.TryFind(AssetId.FromPath("data/missing.json"), out _));
    }

    [Test]
    public void InvalidateIdsRaisesChangedAndPicksUpNewContent()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("data/a.json", Json1);
        AssetCooker cooker = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs);
        using var src = new DevAssetSource(tree.Root, cooker, 0);
        AssetId id = AssetId.FromPath("data/a.json");

        Assert.True(src.TryFind(id, out AssetInfo? oldInfo));
        byte[] oldData = src.Read(oldInfo!, out _).ToArray();

        var raised = new List<AssetId>();
        src.Changed += raised.Add;

        tree.Write("data/a.json", Json2);
        src.Invalidate(new[] { id });

        Assert.True(raised.Contains(id), "Changed should be raised for the invalidated id");
        Assert.Throws<InvalidOperationException>(() => { src.Read(oldInfo!, out _); });

        Assert.True(src.TryFind(id, out AssetInfo? newInfo));
        byte[] newData = src.Read(newInfo!, out _).ToArray();
        Assert.False(oldData.AsSpan().SequenceEqual(newData), "new content should differ from the old cook");
        Assert.SequenceEqual(cooker.CookFile(tree.Root, "data/a.json").Data, newData);
    }

    [Test]
    public void InvalidatingDependencyAlsoInvalidatesDependents()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("shaders/common.glsl", "float f() { return 1.0; }\n");
        tree.Write("shaders/main.frag", "#include \"common.glsl\"\nvoid main() {}\n");
        using var src = new DevAssetSource(tree.Root, AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs), 0);
        AssetId common = AssetId.FromPath("shaders/common.glsl");
        AssetId main = AssetId.FromPath("shaders/main.frag");

        Assert.True(src.TryFind(main, out AssetInfo? mainInfo));
        var raised = new List<AssetId>();
        src.Changed += raised.Add;

        src.Invalidate(new[] { common });

        Assert.True(raised.Contains(common));
        Assert.True(raised.Contains(main), "dependent should be notified");
        Assert.Throws<InvalidOperationException>(() => { src.Read(mainInfo!, out _); });
    }

    [Test]
    public void InvalidateRescansForAddedAndRemovedFiles()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("data/a.json", Json1);
        using var src = new DevAssetSource(tree.Root, AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs), 0);
        AssetId a = AssetId.FromPath("data/a.json");
        AssetId b = AssetId.FromPath("data/b.json");
        Assert.Equal(1, src.IndexedCount);

        // Added file: invisible until a rescan.
        tree.Write("data/b.json", Json2);
        Assert.False(src.TryFind(b, out _), "new file should not be visible before rescan");
        src.Invalidate(new[] { b });
        Assert.Equal(2, src.IndexedCount);
        Assert.True(src.TryFind(b, out AssetInfo? bInfo), "new file should be visible after rescan");
        Assert.NotNull(bInfo);

        // Removed file: gone after rescan.
        File.Delete(Path.Combine(tree.Root, "data", "a.json"));
        src.Invalidate(new[] { a });
        Assert.Equal(1, src.IndexedCount);
        Assert.False(src.TryFind(a, out _), "removed file should no longer resolve");
        Assert.True(src.TryFind(b, out _));
    }

    [Test]
    public void InvalidateEmptyListInvalidatesEverything()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("data/a.json", Json1);
        tree.Write("data/b.json", Json1);
        using var src = new DevAssetSource(tree.Root, AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs), 0);
        AssetId a = AssetId.FromPath("data/a.json");
        AssetId b = AssetId.FromPath("data/b.json");
        Assert.True(src.TryFind(a, out AssetInfo? aInfo));
        Assert.True(src.TryFind(b, out AssetInfo? bInfo));

        var raised = new List<AssetId>();
        src.Changed += raised.Add;
        src.Invalidate(Array.Empty<AssetId>());

        Assert.True(raised.Contains(a), "a should be notified");
        Assert.True(raised.Contains(b), "b should be notified");
        Assert.Throws<InvalidOperationException>(() => { src.Read(aInfo!, out _); });
        Assert.Throws<InvalidOperationException>(() => { src.Read(bInfo!, out _); });
        Assert.True(src.TryFind(a, out _), "assets should re-cook on next open");
    }

    [Test(Category = "slow")]
    public void WatcherDetectsRealFileEditWithinFiveSeconds()
    {
        using var tree = new AssetsTestTree();
        using var jobs = new JobScheduler(2);
        tree.Write("data/a.json", Json1);
        AssetId id = AssetId.FromPath("data/a.json");
        using var src = new DevAssetSource(tree.Root, AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs), 0);
        Assert.True(src.TryFind(id, out AssetInfo? before));
        Assert.NotNull(before);

        using var signalled = new ManualResetEventSlim(false);
        using var watcher = new AssetWatcher(tree.Root);
        watcher.Changed += ids =>
        {
            foreach (AssetId changed in ids)
            {
                if (changed == id)
                {
                    signalled.Set();
                }
            }
        };
        src.Attach(watcher);
        watcher.Start();
        try
        {
            // Give the FileSystemWatcher a moment to arm before editing.
            Thread.Sleep(300);
            tree.Write("data/a.json", Json2);

            bool got = signalled.Wait(5000);
            Assert.True(got, "watcher should report the edited asset within 5 s");
            // DevAssetSource's own handler may run after ours, so poll briefly for the invalidation.
            bool invalidated = false;
            for (int i = 0; i < 100 && !invalidated; i++)
            {
                try
                {
                    src.Read(before!, out _);
                    Thread.Sleep(20);
                }
                catch (InvalidOperationException)
                {
                    invalidated = true;
                }
            }
            Assert.True(invalidated, "the stale slot should be cleared after the watcher event");
            Assert.True(src.TryFind(id, out AssetInfo? after));
            Assert.NotNull(after);
        }
        finally
        {
            watcher.Stop();
        }
    }
}
