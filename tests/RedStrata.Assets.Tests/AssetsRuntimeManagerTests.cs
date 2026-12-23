using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Assets;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>Disposable parsed value that records its own disposal.</summary>
internal sealed class TrackedBlob : IDisposable
{
    private readonly Action _onDispose;
    private int _disposed;

    public TrackedBlob(byte[] bytes, Action onDispose)
    {
        Bytes = bytes;
        _onDispose = onDispose;
    }

    public byte[] Bytes { get; }

    public bool IsDisposed => _disposed != 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _onDispose();
    }
}

/// <summary>Loader for <see cref="TrackedBlob"/> that tracks live instances.</summary>
internal sealed class TrackedBlobLoader : IAssetLoader<TrackedBlob>
{
    private readonly object _gate = new();
    private int _live;

    public int ParseCount { get; private set; }

    public int LiveCount
    {
        get { lock (_gate) return _live; }
    }

    public uint FourCC => AssetTypes.Json;

    public TrackedBlob Parse(ReadOnlySpan<byte> data, AssetInfo info)
    {
        lock (_gate)
        {
            ParseCount++;
            _live++;
        }
        return new TrackedBlob(data.ToArray(), () =>
        {
            lock (_gate) _live--;
        });
    }
}

/// <summary>Runtime tests for AssetManager loading, refcounts, dependencies, failures and hot reload.</summary>
public sealed class AssetsRuntimeManagerTests
{
    /// <summary>Pumps the manager until the task completes, without unwrapping faults.</summary>
    private static void Pump(AssetManager manager, Task task, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Asset task did not complete.");
            manager.ProcessMainThread(TimeSpan.FromMilliseconds(5));
        }
    }

    [Test]
    public void AssetsRuntimeRequestAsyncReturnsReadyValue()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        src.Add("data/hello.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("hello"));
        var log = new List<string>();
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<CountedBlob>(new CountingRawLoader(log));

        AssetHandle<CountedBlob> handle = RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/hello.raw"));

        Assert.True(handle.IsReady);
        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(handle.Value!.Bytes));
        Assert.Equal("data/hello.raw", handle.Value!.Path);
    }

    [Test]
    public void AssetsRuntimeRepeatedRequestsParseOnce()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        src.Add("data/once.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("once"));
        var log = new List<string>();
        var loader = new CountingRawLoader(log);
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<CountedBlob>(loader);

        var handles = new List<AssetHandle<CountedBlob>>();
        for (int i = 0; i < 3; i++)
            handles.Add(RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/once.raw")));

        Assert.Equal(1, loader.ParseCount);
        Assert.True(handles[0].Value == handles[2].Value);
        foreach (AssetHandle<CountedBlob> h in handles) h.Dispose();
    }

    [Test]
    public void AssetsRuntimeLastReleaseUnloadsAndReloadReparses()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        src.Add("data/cycle.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("cycle"));
        var log = new List<string>();
        var loader = new CountingRawLoader(log);
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<CountedBlob>(loader);

        AssetHandle<CountedBlob> first = RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/cycle.raw"));
        first.Dispose();
        Assert.Equal(AssetStatus.Unloaded, first.Status);

        AssetHandle<CountedBlob> second = RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/cycle.raw"));
        Assert.True(second.IsReady);
        Assert.Equal(2, loader.ParseCount);
        second.Dispose();
    }

    [Test]
    public void AssetsRuntimeDependencyLoadsFirstAndIsHeldByDependent()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        AssetInfo dep = src.Add("data/dep.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("dep"));
        src.Add("data/top.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("top"), dep.Id);
        var log = new List<string>();
        var loader = new CountingRawLoader(log);
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<CountedBlob>(loader);

        AssetHandle<CountedBlob> depHandle = RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/dep.raw"));
        AssetHandle<CountedBlob> top = RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/top.raw"));

        Assert.True(top.IsReady);
        Assert.Equal(2, loader.ParseCount);
        Assert.Equal("data/dep.raw", log[0]);

        top.Dispose();
        Assert.True(depHandle.IsReady);
        depHandle.Dispose();
        Assert.Equal(AssetStatus.Unloaded, depHandle.Status);
    }

    [Test]
    public void AssetsRuntimeFailedLoadFaultsWithoutPoisoningLaterLoads()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        src.Add("data/bad.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("bad payload"));
        src.Add("data/good.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("good"));
        var log = new List<string>();
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<CountedBlob>(new CountingRawLoader(log));

        Task<AssetHandle<CountedBlob>> bad = manager.RequestAsync<CountedBlob>("data/bad.raw");
        Pump(manager, bad);
        Assert.True(bad.IsFaulted);
        Assert.True(bad.Exception!.InnerException is System.IO.InvalidDataException);

        AssetHandle<CountedBlob> good = RuntimeTestUtil.Await(manager, manager.RequestAsync<CountedBlob>("data/good.raw"));
        Assert.True(good.IsReady);
        Assert.Equal("good", System.Text.Encoding.UTF8.GetString(good.Value!.Bytes));
        good.Dispose();
    }

    [Test]
    public void AssetsRuntimeHotReloadBumpsVersionAndReleasesOldValue()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        src.Add("data/live.json", AssetTypes.Json, RuntimeTestUtil.Bytes("v1"));
        var loader = new TrackedBlobLoader();
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<TrackedBlob>(loader);
        var changes = new List<int>();
        manager.AssetChanged += (_, version) => changes.Add(version);

        AssetHandle<TrackedBlob> handle = RuntimeTestUtil.Await(manager, manager.RequestAsync<TrackedBlob>("data/live.json"));
        TrackedBlob oldValue = handle.Value!;
        Assert.Equal(1, handle.Version);

        src.Modify("data/live.json", RuntimeTestUtil.Bytes("v2"));
        // The value is loaded by a worker thread, which can wait for a processor on a busy machine.
        long deadline = Environment.TickCount64 + 10_000;
        while (handle.Version < 2 && Environment.TickCount64 < deadline)
        {
            manager.ProcessMainThread(TimeSpan.FromMilliseconds(5));
            Thread.Sleep(1);
        }

        Assert.Equal(2, handle.Version);
        Assert.Equal(AssetStatus.Ready, handle.Status);
        Assert.Equal("v2", System.Text.Encoding.UTF8.GetString(handle.Value!.Bytes));
        Assert.True(oldValue.IsDisposed);
        Assert.Equal(1, changes.Count);
        Assert.Equal(2, changes[0]);
        handle.Dispose();
    }

    [Test]
    public void AssetsRuntimeOverlappingRequestsShareOneDecode()
    {
        using var jobs = new JobScheduler(4, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        src.Add("data/shared.raw", AssetTypes.Raw, RuntimeTestUtil.Bytes("shared"));
        var log = new List<string>();
        var loader = new CountingRawLoader(log);
        using var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<CountedBlob>(loader);

        var tasks = new List<Task<AssetHandle<CountedBlob>>>();
        for (int i = 0; i < 16; i++)
            tasks.Add(manager.RequestAsync<CountedBlob>("data/shared.raw"));
        foreach (Task<AssetHandle<CountedBlob>> t in tasks) Pump(manager, t);

        Assert.Equal(1, loader.ParseCount);
        foreach (Task<AssetHandle<CountedBlob>> t in tasks)
        {
            Assert.True(t.Result.IsReady);
            Assert.True(t.Result.Value == tasks[0].Result.Value);
            t.Result.Dispose();
        }
    }

    [Test]
    public void AssetsRuntimeReleaseAllLeavesNoLiveValues()
    {
        using var jobs = new JobScheduler(2, "test");
        var src = new MemSource("mem", 0);
        using var db = new AssetDatabase();
        db.Mount(src);
        for (int i = 0; i < 4; i++)
            src.Add($"data/item{i}.json", AssetTypes.Json, RuntimeTestUtil.Bytes($"item{i}"));
        var loader = new TrackedBlobLoader();
        var manager = new AssetManager(db, jobs);
        manager.RegisterLoader<TrackedBlob>(loader);

        var handles = new List<AssetHandle<TrackedBlob>>();
        for (int i = 0; i < 4; i++)
            handles.Add(RuntimeTestUtil.Await(manager, manager.RequestAsync<TrackedBlob>($"data/item{i}.json")));
        Assert.Equal(4, loader.LiveCount);

        foreach (AssetHandle<TrackedBlob> h in handles) h.Dispose();
        Assert.Equal(0, loader.LiveCount);

        var more = RuntimeTestUtil.Await(manager, manager.RequestAsync<TrackedBlob>("data/item0.json"));
        Assert.Equal(1, loader.LiveCount);
        TrackedBlob held = more.Value!;
        manager.Dispose();
        Assert.Equal(0, loader.LiveCount);
        Assert.True(held.IsDisposed);
    }
}
