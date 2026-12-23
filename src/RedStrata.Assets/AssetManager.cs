using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using RedStrata.Core.Jobs;

namespace RedStrata.Assets;

/// <summary>Lifecycle state of a cached asset.</summary>
public enum AssetStatus { Unloaded, Loading, Ready, Failed }

/// <summary>Parses one asset type. <see cref="Parse"/> may run on a worker thread and must not touch engine state.</summary>
public interface IAssetLoader<T> where T : class
{
    /// <summary>Four-character type code this loader handles.</summary>
    uint FourCC { get; }

    /// <summary>Builds the asset from bytes. Must copy anything it keeps; the span is only valid during the call.</summary>
    T Parse(ReadOnlySpan<byte> data, AssetInfo info);

    /// <summary>Optional main-thread step (GPU upload, registration) run before the asset is published.</summary>
    void FinalizeOnMainThread(T asset) { }
}

internal interface ILoaderBox
{
    uint FourCC { get; }
    object Parse(ReadOnlySpan<byte> data, AssetInfo info);
    void RunFinalizer(object asset);
}

internal sealed class LoaderBox<T> : ILoaderBox where T : class
{
    private readonly IAssetLoader<T> _loader;

    public LoaderBox(IAssetLoader<T> loader) => _loader = loader;

    public uint FourCC => _loader.FourCC;

    public object Parse(ReadOnlySpan<byte> data, AssetInfo info) => _loader.Parse(data, info);

    public void RunFinalizer(object asset) => _loader.FinalizeOnMainThread((T)asset);
}

internal sealed class AssetState
{
    public AssetState(AssetId id) => Id = id;

    public AssetId Id { get; }
    public AssetStatus Status;
    public object? Value;
    public AssetInfo? Info;
    public Exception? Error;
    public int RefCount;
    public int Version;
    public AssetId[] Retained = Array.Empty<AssetId>();
    public bool Busy;
    public bool Pending;
    public bool ReloadRequested;
    public List<Action<Exception?>>? Waiters;
}

/// <summary>
/// Typed reference to a cached asset. Holds one reference count; call <see cref="Dispose"/> exactly once
/// per handle value (copies share the same count).
/// </summary>
public readonly struct AssetHandle<T> : IDisposable where T : class
{
    private readonly AssetManager? _manager;
    private readonly AssetState? _state;

    internal AssetHandle(AssetManager manager, AssetState state)
    {
        _manager = manager;
        _state = state;
    }

    /// <summary>True when the handle refers to an asset.</summary>
    public bool IsValid => _state is not null;
    /// <summary>Asset id, or default when invalid.</summary>
    public AssetId Id => _state is null ? default : _state.Id;
    /// <summary>Current status.</summary>
    public AssetStatus Status => _state is null ? AssetStatus.Unloaded : _state.Status;
    /// <summary>True when the value is available.</summary>
    public bool IsReady => Status == AssetStatus.Ready;
    /// <summary>Incremented each time a hot reload publishes a new value.</summary>
    public int Version => _state is null ? 0 : _state.Version;
    /// <summary>Last load error, if any.</summary>
    public Exception? Error => _state?.Error;
    /// <summary>The loaded value, or null when not ready. Main thread only.</summary>
    public T? Value => _state?.Value as T;

    /// <summary>Releases this handle's reference.</summary>
    public void Dispose()
    {
        if (_state is not null) _manager!.ReleaseState(_state);
    }
}

/// <summary>
/// Main-thread asset cache. Sync <see cref="Load{T}"/> and async <see cref="RequestAsync{T}"/> share one
/// cache. Workers only read and parse; publishing (dependency acquire, finalizer, swap) runs in
/// <see cref="ProcessMainThread"/>. Source change events are queued and applied there as hot reloads.
/// </summary>
/// <remarks>
/// Known limitation: an async asset's dependencies are resolved synchronously on the main thread during
/// publish, so they are not parsed in parallel. During a hot reload a dependent may briefly see the previous
/// value of a dependency that has not been republished yet.
/// </remarks>
public sealed class AssetManager : IDisposable
{
    private const int MaxDependencyDepth = 32;

    private readonly AssetDatabase _db;
    private readonly JobScheduler _jobs;
    private readonly Dictionary<Type, ILoaderBox> _byType = new();
    private readonly Dictionary<uint, ILoaderBox> _byFourCC = new();
    private readonly Dictionary<AssetId, AssetState> _states = new();
    private readonly ConcurrentQueue<AssetId> _changes = new();
    private readonly ConcurrentQueue<Completion> _completions = new();
    private readonly Action<AssetId> _onSourceChanged;

    /// <summary>Creates a manager over <paramref name="db"/>. Call from the main thread.</summary>
    public AssetManager(AssetDatabase db, JobScheduler jobs)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _onSourceChanged = id => _changes.Enqueue(id);
        _db.Changed += _onSourceChanged;
    }

    /// <summary>Raised on the main thread after a hot reload publishes a new version (version is at least 2).</summary>
    public event Action<AssetId, int>? AssetChanged;

    /// <summary>Raised on the main thread when a load or hot reload fails.</summary>
    public event Action<AssetId, Exception>? ReloadFailed;

    /// <summary>Registers a loader for <typeparamref name="T"/>. Main thread only, before loading.</summary>
    public void RegisterLoader<T>(IAssetLoader<T> loader) where T : class
    {
        ArgumentNullException.ThrowIfNull(loader);
        if (_byFourCC.ContainsKey(loader.FourCC))
            throw new InvalidOperationException($"A loader for '{AssetTypes.ToCode(loader.FourCC)}' is already registered.");
        if (_byType.ContainsKey(typeof(T)))
            throw new InvalidOperationException($"A loader for type {typeof(T).Name} is already registered.");

        var box = new LoaderBox<T>(loader);
        _byFourCC[loader.FourCC] = box;
        _byType[typeof(T)] = box;
    }

    /// <summary>Synchronously loads an asset, including its dependencies. Main thread only.</summary>
    public AssetHandle<T> Load<T>(string path) where T : class
    {
        RequireLoader<T>();
        AssetId id = AssetId.FromPath(path);
        AssetState state = AcquireSync(id, 0);
        if (state.Value is not T)
        {
            ReleaseState(state);
            throw new InvalidOperationException($"Asset '{path}' is not of type {typeof(T).Name}.");
        }
        return new AssetHandle<T>(this, state);
    }

    /// <summary>
    /// Requests an asset without blocking. Parsing runs on a worker; the returned task completes on the main
    /// thread inside <see cref="ProcessMainThread"/>.
    /// </summary>
    public Task<AssetHandle<T>> RequestAsync<T>(string path) where T : class
    {
        RequireLoader<T>();
        AssetId id = AssetId.FromPath(path);
        AssetState state = GetOrCreate(id);
        state.RefCount++;

        if (state.Status == AssetStatus.Ready)
            return Task.FromResult(new AssetHandle<T>(this, state));

        var tcs = new TaskCompletionSource<AssetHandle<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        (state.Waiters ??= new List<Action<Exception?>>()).Add(error =>
        {
            if (error is null)
            {
                tcs.TrySetResult(new AssetHandle<T>(this, state));
            }
            else
            {
                ReleaseState(state);
                tcs.TrySetException(error);
            }
        });

        if (!state.Pending)
        {
            if (!_db.TryFind(id, out AssetInfo? info))
            {
                FailState(state, new AssetNotFoundException(id));
            }
            else if (!_byFourCC.TryGetValue(info.FourCC, out ILoaderBox? box))
            {
                FailState(state, new InvalidOperationException($"No loader for '{info.Path}'."));
            }
            else
            {
                StartAsync(state, box, info);
            }
        }
        return tcs.Task;
    }

    /// <summary>
    /// Applies queued source changes and completed async loads. Spends roughly <paramref name="budget"/>
    /// on completions (at least one is processed when available). Returns the number of completions applied.
    /// </summary>
    public int ProcessMainThread(TimeSpan budget)
    {
        ProcessChanges();

        var sw = Stopwatch.StartNew();
        int done = 0;
        while (_completions.TryDequeue(out Completion completion))
        {
            CompleteAsync(completion);
            done++;
            if (sw.Elapsed >= budget) break;
        }
        return done;
    }

    /// <summary>Releases all values and disposes them. Handles held past this point become invalid.</summary>
    public void Dispose()
    {
        _db.Changed -= _onSourceChanged;
        foreach (AssetState state in _states.Values)
        {
            (state.Value as IDisposable)?.Dispose();
            state.Value = null;
            state.Retained = Array.Empty<AssetId>();
            state.Status = AssetStatus.Unloaded;
        }
    }

    internal void ReleaseState(AssetState state)
    {
        if (state.RefCount <= 0) return;
        state.RefCount--;
        if (state.RefCount == 0 && state.Status == AssetStatus.Ready)
            Unload(state);
    }

    private void Unload(AssetState state)
    {
        object? value = state.Value;
        AssetId[] deps = state.Retained;
        state.Value = null;
        state.Retained = Array.Empty<AssetId>();
        state.Status = AssetStatus.Unloaded;
        foreach (AssetId dep in deps) ReleaseId(dep);
        (value as IDisposable)?.Dispose();
    }

    private void ReleaseId(AssetId id)
    {
        if (_states.TryGetValue(id, out AssetState? state)) ReleaseState(state);
    }

    private AssetState GetOrCreate(AssetId id)
    {
        if (!_states.TryGetValue(id, out AssetState? state))
        {
            state = new AssetState(id);
            _states[id] = state;
        }
        return state;
    }

    private ILoaderBox RequireLoader<T>() where T : class
    {
        if (_byType.TryGetValue(typeof(T), out ILoaderBox? box)) return box;
        throw new InvalidOperationException($"No loader registered for {typeof(T).Name}.");
    }

    /// <summary>Returns a state with one extra reference, loaded if needed. Throws on failure (reference released).</summary>
    private AssetState AcquireSync(AssetId id, int depth)
    {
        if (depth > MaxDependencyDepth)
            throw new InvalidOperationException($"Asset dependency depth exceeded {MaxDependencyDepth} at {id}.");

        AssetState state = GetOrCreate(id);
        state.RefCount++;
        if (state.Status == AssetStatus.Ready) return state;

        try
        {
            LoadSync(state, depth);
        }
        catch
        {
            state.RefCount--;
            throw;
        }
        return state;
    }

    private void LoadSync(AssetState state, int depth)
    {
        if (state.Busy)
            throw new InvalidOperationException($"Asset dependency cycle through {state.Id}.");

        if (!_db.TryFind(state.Id, out AssetInfo? info))
        {
            var notFound = new AssetNotFoundException(state.Id);
            state.Error = notFound;
            if (state.Value is null) state.Status = AssetStatus.Failed;
            throw notFound;
        }
        if (!_byFourCC.TryGetValue(info.FourCC, out ILoaderBox? box))
        {
            var noLoader = new InvalidOperationException($"No loader for '{AssetTypes.ToCode(info.FourCC)}' ({info.Path}).");
            state.Error = noLoader;
            if (state.Value is null) state.Status = AssetStatus.Failed;
            throw noLoader;
        }

        state.Busy = true;
        try
        {
            ReadOnlySpan<byte> data = info.Source.Read(info, out byte[]? owned);
            object value = box.Parse(data, info);
            GC.KeepAlive(owned);
            ApplyParsed(state, box, info, value, depth);
        }
        catch (Exception e)
        {
            state.Error = e;
            if (state.Value is null) state.Status = AssetStatus.Failed;
            throw;
        }
        finally
        {
            state.Busy = false;
        }
    }

    /// <summary>Acquires dependencies, runs the finalizer and swaps in the new value. Main thread only.</summary>
    private void ApplyParsed(AssetState state, ILoaderBox box, AssetInfo info, object value, int depth)
    {
        AssetId[] deps = info.Dependencies;
        int acquired = 0;
        try
        {
            for (; acquired < deps.Length; acquired++)
                AcquireSync(deps[acquired], depth + 1);
            box.RunFinalizer(value);
        }
        catch
        {
            for (int i = 0; i < acquired; i++) ReleaseId(deps[i]);
            (value as IDisposable)?.Dispose();
            throw;
        }

        object? old = state.Value;
        AssetId[] oldDeps = state.Retained;
        state.Value = value;
        state.Info = info;
        state.Retained = deps;
        state.Status = AssetStatus.Ready;
        state.Error = null;

        // Acquire-before-release keeps shared dependencies alive across a reload.
        foreach (AssetId dep in oldDeps) ReleaseId(dep);
        (old as IDisposable)?.Dispose();
    }

    private void StartAsync(AssetState state, ILoaderBox box, AssetInfo info)
    {
        state.Pending = true;
        if (state.Status != AssetStatus.Ready) state.Status = AssetStatus.Loading;
        var job = new AsyncParse(this, state, box, info);
        _jobs.Schedule(static s => ((AsyncParse)s!).Run(), job, JobPriority.Normal);
    }

    private void CompleteAsync(Completion completion)
    {
        AssetState state = completion.State;
        state.Pending = false;

        Exception? error = completion.Error;
        if (error is null)
        {
            try
            {
                ApplyParsed(state, completion.Box, completion.Info, completion.Value!, 0);
            }
            catch (Exception e)
            {
                error = e;
            }
        }

        if (error is not null)
        {
            state.Error = error;
            if (state.Value is null) state.Status = AssetStatus.Failed;
            ReloadFailed?.Invoke(state.Id, error);
            NotifyWaiters(state, error);
        }
        else
        {
            state.Version++;
            NotifyWaiters(state, null);
            if (state.Version > 1) AssetChanged?.Invoke(state.Id, state.Version);
        }

        if (state.ReloadRequested)
        {
            state.ReloadRequested = false;
            if (_db.TryFind(state.Id, out AssetInfo? info) && _byFourCC.TryGetValue(info.FourCC, out ILoaderBox? box))
                StartAsync(state, box, info);
        }
    }

    private void ProcessChanges()
    {
        if (_changes.IsEmpty) return;

        var changed = new HashSet<AssetId>();
        while (_changes.TryDequeue(out AssetId id)) changed.Add(id);

        // Expand to transitive dependents.
        var toReload = new HashSet<AssetId>(changed);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (AssetState s in _states.Values)
            {
                if (s.Info is null || toReload.Contains(s.Id)) continue;
                foreach (AssetId dep in s.Info.Dependencies)
                {
                    if (toReload.Contains(dep))
                    {
                        toReload.Add(s.Id);
                        grew = true;
                        break;
                    }
                }
            }
        }

        foreach (AssetId id in toReload)
        {
            if (!_states.TryGetValue(id, out AssetState? state) || state.Status == AssetStatus.Unloaded) continue;

            if (state.Pending)
            {
                state.ReloadRequested = true;
                continue;
            }
            if (!_db.TryFind(id, out AssetInfo? info))
            {
                ReloadFailed?.Invoke(id, new AssetNotFoundException(id));
                continue;
            }
            if (!_byFourCC.TryGetValue(info.FourCC, out ILoaderBox? box)) continue;
            StartAsync(state, box, info);
        }
    }

    private void FailState(AssetState state, Exception error)
    {
        state.Error = error;
        if (state.Value is null) state.Status = AssetStatus.Failed;
        NotifyWaiters(state, error);
    }

    private static void NotifyWaiters(AssetState state, Exception? error)
    {
        List<Action<Exception?>>? list = state.Waiters;
        if (list is null) return;
        state.Waiters = null;
        foreach (Action<Exception?> waiter in list) waiter(error);
    }

    private readonly record struct Completion(AssetState State, ILoaderBox Box, AssetInfo Info, object? Value, Exception? Error);

    /// <summary>Worker-side job: reads and parses bytes, then queues the result for the main thread.</summary>
    private sealed class AsyncParse
    {
        private readonly AssetManager _manager;
        private readonly AssetState _state;
        private readonly ILoaderBox _box;
        private readonly AssetInfo _info;

        public AsyncParse(AssetManager manager, AssetState state, ILoaderBox box, AssetInfo info)
        {
            _manager = manager;
            _state = state;
            _box = box;
            _info = info;
        }

        public void Run()
        {
            object? value = null;
            Exception? error = null;
            try
            {
                ReadOnlySpan<byte> data = _info.Source.Read(_info, out byte[]? owned);
                value = _box.Parse(data, _info);
                GC.KeepAlive(owned);
            }
            catch (Exception e)
            {
                error = e;
            }
            _manager._completions.Enqueue(new Completion(_state, _box, _info, value, error));
        }
    }
}
