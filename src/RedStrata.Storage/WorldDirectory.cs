using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Storage;

/// <summary>Result of reading one region or global section from disk.</summary>
public enum RegionLoadStatus
{
    /// <summary>The manifest has no entry for the requested section.</summary>
    NotPresent,

    /// <summary>The section was read and verified.</summary>
    Loaded,

    /// <summary>The section exists in the manifest but its file is missing or corrupt. Never regenerated.</summary>
    Failed,
}

/// <summary>
/// Detailed result of a verified read. Distinguishes damaged data (which an operator must resolve)
/// from transient IO failures (which may succeed on retry).
/// </summary>
public enum RegionReadStatus
{
    /// <summary>The manifest has no entry for the requested section.</summary>
    NotPresent,

    /// <summary>The section was read, checksum-verified and unwrapped.</summary>
    Ok,

    /// <summary>
    /// The file is damaged: hash or size mismatch, envelope or format error, or the file the manifest
    /// references is absent. Retrying does not help; the file must not be overwritten.
    /// </summary>
    Corrupt,

    /// <summary>The file system failed (I/O or access error). The data may be intact; retrying may succeed.</summary>
    IoError,
}

/// <summary>Raised on the writer thread after a revision has been published.</summary>
public sealed class CommitEventArgs(long revision) : EventArgs
{
    /// <summary>Revision that was just published.</summary>
    public long Revision { get; } = revision;
}

/// <summary>
/// A world folder: exclusive lock, content-addressed region and global files, and a manifest
/// that names the current revision. Commits are asynchronous and coalesce into the pending batch.
/// All file access goes through <see cref="IFileSystem"/>; the only direct file handle in the
/// storage layer is the physical lock file behind <see cref="FileWorldLock"/>.
/// </summary>
public sealed partial class WorldDirectory : IDisposable
{
    /// <summary>
    /// Format of a new world, and the oldest one that is written. Format 2 numbers materials by a palette of the world. A world
    /// with a lower number is upgraded when it opens; one with this number or a higher one is used as it is.
    /// </summary>
    public const ushort BaseFormat = 2;

    /// <summary>
    /// Newest format this version reads and writes. Format 3 adds chunks with partly filled cells and data of the game in a
    /// region. A world gets it with the first commit that needs it (<see cref="WorldSnapshot.RequireFormat"/>), so that a world
    /// without either still opens in an older version, which refuses a higher number than it knows.
    /// </summary>
    public const ushort CurrentFormat = 3;

    private const string ManifestName = "manifest.rsm";
    private const string RegionMagic = "RSRG";
    private const string GlobalMagic = "RSGL";

    private readonly IFileSystem _fs;
    private readonly string _root;
    private readonly IWorldLock _worldLock;
    private readonly object _gate = new();
    private readonly object _fileLock = new();
    private readonly Thread _writer;

    // Guarded by _gate.
    private Batch? _pending;
    private long _lastAssignedRevision;
    private long _committed;
    private bool _hold;
    private bool _disposed;

    // Written by the writer thread under _fileLock; other threads read it under the lock.
    private Generation _current;

    /// <summary>The commit before the current one. Its files stay on disk, so that a lost manifest costs one commit.</summary>
    private Generation? _previous;

    private WorldDirectory(IFileSystem fs, string root, IWorldLock worldLock, Generation current, Generation? previous)
    {
        _fs = fs;
        _root = root;
        _worldLock = worldLock;
        _current = current;
        _previous = previous;
        _lastAssignedRevision = current.Manifest.Revision;
        _committed = current.Manifest.Revision;
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "RedStrata.WorldWriter" };
    }

    /// <summary>Raised on the writer thread after each published revision.</summary>
    public event EventHandler<CommitEventArgs>? Committed;

    /// <summary>World identifier from the manifest.</summary>
    public Guid WorldId
    {
        get { lock (_fileLock) { return _current.Manifest.WorldId; } }
    }

    /// <summary>Format number of the stored world. It rises only with <see cref="WorldSnapshot.RequireFormat"/>.</summary>
    public ushort Format
    {
        get { lock (_fileLock) { return _current.Manifest.Format; } }
    }

    /// <summary>True when nothing was ever stored, or everything was removed.</summary>
    public bool IsEmpty
    {
        get { lock (_fileLock) { return _current.Regions.Count + _current.Globals.Count == 0; } }
    }

    /// <summary>Highest revision that has been published to disk.</summary>
    public long CommittedRevision => Volatile.Read(ref _committed);

    /// <summary>
    /// Opens (or creates) a world folder on the host file system. See <see cref="Open(IFileSystem, string, Func{string, IWorldLock}?)"/>.
    /// </summary>
    public static WorldDirectory Open(string root) => Open(new PhysicalFileSystem(), root);

    /// <summary>
    /// Opens (or creates) a world folder. Takes the exclusive world lock, loads or creates the
    /// manifest, puts files that no manifest names into the <c>quarantine</c> folder and starts the background writer.
    /// A missing or damaged manifest falls back to the previous one, see <see cref="UsedPreviousManifest"/>.
    /// </summary>
    /// <param name="fs">File system that holds the world. All reads and writes go through it.</param>
    /// <param name="root">World folder path.</param>
    /// <param name="acquireLock">Lock provider for the lock file path. Defaults to <see cref="FileWorldLock.Acquire"/>.</param>
    /// <exception cref="WorldLockedException">Another handle holds the lock.</exception>
    /// <exception cref="StorageCorruptException">
    /// The manifest is damaged, or missing in a folder with world files, and the previous one cannot be used. No file was changed.
    /// </exception>
    /// <exception cref="StorageVersionException">A newer version wrote the manifest. No file was changed.</exception>
    public static WorldDirectory Open(IFileSystem fs, string root, Func<string, IWorldLock>? acquireLock = null) =>
        Open(fs, root, acquireLock, QuarantineBytes, QuarantineFiles);

    internal static WorldDirectory Open(IFileSystem fs, string root, Func<string, IWorldLock>? acquireLock, long quarantineBytes, int quarantineFiles)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentException.ThrowIfNullOrEmpty(root);
        string full = Path.GetFullPath(root);
        fs.CreateDirectory(full);
        fs.CreateDirectory(Path.Combine(full, "regions"));
        fs.CreateDirectory(Path.Combine(full, "globals"));
        fs.CreateDirectory(Path.Combine(full, "backups"));

        IWorldLock worldLock = (acquireLock ?? (static p => FileWorldLock.Acquire(p)))(Path.Combine(full, "world.lock"));
        try
        {
            (Generation current, Generation? previous, bool fallback) = LoadGenerations(fs, full);
            var world = new WorldDirectory(fs, full, worldLock, current, previous) { UsedPreviousManifest = fallback };
            world.PutUnknownFilesAside(Math.Max(quarantineBytes, current.Bytes), quarantineFiles);
            world._writer.Start();
            return world;
        }
        catch
        {
            worldLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Queues a snapshot for commit. Snapshots arriving while a batch is pending are merged into it
    /// (latest wins). The returned task completes with the revision that contains the snapshot.
    /// </summary>
    public Task<long> Commit(WorldSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Enqueue(snapshot, null);
    }

    /// <summary>
    /// Like <see cref="Commit(WorldSnapshot)"/>, but the writer thread makes the snapshot, so that encoding costs the caller
    /// nothing. Commits keep their order. When <paramref name="build"/> throws, the commit and those merged with it fail.
    /// </summary>
    public Task<long> Commit(Func<WorldSnapshot> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return Enqueue(null, build);
    }

    private Task<long> Enqueue(WorldSnapshot? snapshot, Func<WorldSnapshot>? build)
    {
        var tcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pending ??= new Batch(++_lastAssignedRevision);
            if (build is not null)
            {
                _pending.Parts.Add(build);
            }
            else
            {
                var copy = new WorldSnapshot(); // the caller may go on with its own
                copy.MergeFrom(snapshot!);
                _pending.Parts.Add(() => copy);
            }

            _pending.Waiters.Add(tcs);
            Monitor.PulseAll(_gate);
        }

        return tcs.Task;
    }

    /// <summary>Blocks until <see cref="CommittedRevision"/> reaches <paramref name="revision"/>.</summary>
    /// <returns>True if the revision was reached; false on timeout or disposal.</returns>
    public bool WaitForCommit(long revision, int timeoutMs = Timeout.Infinite)
    {
        lock (_gate)
        {
            while (_committed < revision && !_disposed)
            {
                if (!Monitor.Wait(_gate, timeoutMs))
                {
                    break;
                }
            }

            return _committed >= revision;
        }
    }

    /// <summary>Reads and verifies one region. Corruption yields <see cref="RegionLoadStatus.Failed"/>.</summary>
    public RegionLoadStatus TryReadRegion(RegionPos pos, out byte[]? payload) =>
        ToLoadStatus(ReadRegion(pos, out payload));

    /// <summary>Reads and verifies one global section. Corruption yields <see cref="RegionLoadStatus.Failed"/>.</summary>
    public RegionLoadStatus TryReadGlobal(string name, out byte[]? payload) =>
        ToLoadStatus(ReadGlobal(name, out payload));

    /// <summary>
    /// Reads and verifies one region, reporting corruption and IO failure separately.
    /// <paramref name="payload"/> is non-null only when the result is <see cref="RegionReadStatus.Ok"/>.
    /// </summary>
    public RegionReadStatus ReadRegion(RegionPos pos, out byte[]? payload)
    {
        lock (_fileLock)
        {
            if (!_current.Regions.TryGetValue(pos, out RegionEntry entry))
            {
                payload = null;
                return RegionReadStatus.NotPresent;
            }

            string path = Path.Combine(_root, "regions", RegionFileName(pos, entry.Hash));
            return ReadVerified(path, entry.Hash, entry.Size, RegionMagic, out payload);
        }
    }

    /// <summary>
    /// Reads and verifies one global section, reporting corruption and IO failure separately.
    /// <paramref name="payload"/> is non-null only when the result is <see cref="RegionReadStatus.Ok"/>.
    /// </summary>
    public RegionReadStatus ReadGlobal(string name, out byte[]? payload)
    {
        lock (_fileLock)
        {
            if (!_current.Globals.TryGetValue(name, out GlobalEntry entry))
            {
                payload = null;
                return RegionReadStatus.NotPresent;
            }

            string path = Path.Combine(_root, "globals", GlobalFileName(name, entry.Hash));
            return ReadVerified(path, entry.Hash, entry.Size, GlobalMagic, out payload);
        }
    }

    /// <summary>Path of the current file of a global section, or null when there is none. The next commit may delete the file.</summary>
    public string? GlobalPath(string name)
    {
        lock (_fileLock)
        {
            return _current.Globals.TryGetValue(name, out GlobalEntry entry)
                ? Path.Combine(_root, "globals", GlobalFileName(name, entry.Hash))
                : null;
        }
    }

    private static RegionLoadStatus ToLoadStatus(RegionReadStatus status) => status switch
    {
        RegionReadStatus.NotPresent => RegionLoadStatus.NotPresent,
        RegionReadStatus.Ok => RegionLoadStatus.Loaded,
        _ => RegionLoadStatus.Failed,
    };

    /// <summary>Stops the writer after it publishes any pending batch, then releases the world lock.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _hold = false;
            Monitor.PulseAll(_gate);
        }

        if (_writer.IsAlive)
        {
            _writer.Join();
        }

        _worldLock.Dispose();
    }

    /// <summary>Test hook: while held, the writer does not take batches.</summary>
    internal void Hold(bool hold)
    {
        lock (_gate)
        {
            _hold = hold;
            Monitor.PulseAll(_gate);
        }
    }

    private void WriterLoop()
    {
        while (true)
        {
            Batch batch;
            lock (_gate)
            {
                while ((_pending == null || _hold) && !_disposed)
                {
                    Monitor.Wait(_gate);
                }

                if (_pending == null)
                {
                    return;
                }

                batch = _pending;
                _pending = null;
            }

            try
            {
                foreach (Func<WorldSnapshot> part in batch.Parts) batch.Snapshot.MergeFrom(part());
                CommitBatch(batch);
                lock (_gate)
                {
                    _committed = batch.Revision;
                    Monitor.PulseAll(_gate);
                }

                foreach (TaskCompletionSource<long> w in batch.Waiters)
                {
                    w.TrySetResult(batch.Revision);
                }

                try
                {
                    Committed?.Invoke(this, new CommitEventArgs(batch.Revision));
                }
                catch (Exception)
                {
                    // A faulty subscriber must not stop the writer; the revision is already durable.
                }
            }
            catch (Exception ex)
            {
                foreach (TaskCompletionSource<long> w in batch.Waiters)
                {
                    w.TrySetException(ex);
                }
            }
        }
    }

    private void CommitBatch(Batch batch)
    {
        var newRegions = new List<(RegionPos Pos, RegionEntry Entry)>(batch.Snapshot.RegionSets.Count);
        var newGlobals = new List<GlobalEntry>(batch.Snapshot.GlobalSets.Count);
        try
        {
            CommitBatch(batch, newRegions, newGlobals);
        }
        catch
        {
            // Nothing names these files unless a later commit has the same content.
            foreach ((RegionPos pos, RegionEntry entry) in newRegions) _staleRegions.Add((pos, entry.Hash));
            foreach (GlobalEntry g in newGlobals) _staleGlobals.Add((g.Name, g.Hash));
            throw;
        }
    }

    private void CommitBatch(Batch batch, List<(RegionPos Pos, RegionEntry Entry)> newRegions, List<GlobalEntry> newGlobals)
    {
        WorldSnapshot s = batch.Snapshot;

        // Phase 1: write content-addressed files. Only the writer thread creates them, and each
        // name includes the content hash, so existing files are never overwritten (dedup).
        foreach (KeyValuePair<long, byte[]> kv in s.RegionSets)
        {
            RegionPos pos = RegionPos.FromKey(kv.Key);
            byte[] env = Envelope.Wrap("RSRG"u8, kv.Value);
            ulong hash = XxHash64.Compute(env);
            WriteContent(Path.Combine(_root, "regions", RegionFileName(pos, hash)), env, _current.Names(pos, hash));
            newRegions.Add((pos, new RegionEntry(pos, hash, env.Length)));
        }

        foreach (KeyValuePair<string, byte[]> kv in s.GlobalSets)
        {
            byte[] env = Envelope.Wrap("RSGL"u8, kv.Value);
            ulong hash = XxHash64.Compute(env);
            WriteContent(Path.Combine(_root, "globals", GlobalFileName(kv.Key, hash)), env, _current.Names(kv.Key, hash));
            newGlobals.Add(new GlobalEntry(kv.Key, hash, env.Length));
        }

        // Phase 2: build, write and install the manifest. Only this thread changes the generations, so it reads them without the
        // lock, and readers wait for the switch only, not for the disk.
        {
            var regions = new Dictionary<RegionPos, RegionEntry>(_current.Regions);
            foreach (long key in s.RegionRetires)
            {
                regions.Remove(RegionPos.FromKey(key));
            }

            foreach ((RegionPos pos, RegionEntry entry) in newRegions)
            {
                regions[pos] = entry;
            }

            var globals = new Dictionary<string, GlobalEntry>(_current.Globals, StringComparer.Ordinal);
            foreach (string name in s.GlobalRetires)
            {
                globals.Remove(name);
            }

            foreach (GlobalEntry g in newGlobals)
            {
                globals[g.Name] = g;
            }

            var schemas = new Dictionary<ushort, ushort>();
            foreach (SchemaEntry e in _current.Manifest.Schemas)
            {
                schemas[e.Id] = e.Version;
            }

            foreach (KeyValuePair<ushort, ushort> kv in s.SchemaSets)
            {
                schemas[kv.Key] = kv.Value;
            }

            if (regions.Count > ManifestCodec.MaxRegions || globals.Count > ManifestCodec.MaxGlobals)
            {
                throw new InvalidOperationException("Commit would exceed manifest region or global limits.");
            }

            var schemaArray = new SchemaEntry[schemas.Count];
            int si = 0;
            foreach (KeyValuePair<ushort, ushort> kv in schemas)
            {
                schemaArray[si++] = new SchemaEntry(kv.Key, kv.Value);
            }

            var regionArray = new RegionEntry[regions.Count];
            regions.Values.CopyTo(regionArray, 0);
            var globalArray = new GlobalEntry[globals.Count];
            globals.Values.CopyTo(globalArray, 0);

            var next = new WorldManifest(
                _current.Manifest.WorldId,
                batch.Revision,
                s.Header ?? _current.Manifest.Header,
                schemaArray,
                globalArray,
                regionArray)
            {
                Format = Math.Max(s.Format, _current.Manifest.Format),
            };

            if (next.Format == _current.Manifest.Format) KeepCurrentGeneration();
            else DropPreviousGeneration(); // before the switch, so that no crash leaves both
            _fs.WriteAllBytesAtomic(Path.Combine(_root, ManifestName), ManifestCodec.Encode(next));
            Generation old = _current;
            var installed = new Generation(next);
            lock (_fileLock) _current = installed;
            // A reader holds the lock while it reads, so from here on nobody uses a file that only the old one names.
            if (!ReferenceEquals(old, _previous)) MarkStale(old, _current);
            DeleteStaleFiles();
        }
    }

    private RegionReadStatus ReadVerified(string path, ulong hash, long size, string magic, out byte[]? payload)
    {
        payload = null;
        try
        {
            byte[] file = _fs.ReadAllBytes(path);
            if (file.Length != size || XxHash64.Compute(file) != hash)
            {
                return RegionReadStatus.Corrupt;
            }

            payload = Envelope.Unwrap(System.Text.Encoding.ASCII.GetBytes(magic), file);
            return RegionReadStatus.Ok;
        }
        catch (FileNotFoundException)
        {
            // The manifest references a file that is gone: data loss, not a transient failure.
            payload = null;
            return RegionReadStatus.Corrupt;
        }
        catch (DirectoryNotFoundException)
        {
            payload = null;
            return RegionReadStatus.Corrupt;
        }
        catch (IOException)
        {
            payload = null;
            return RegionReadStatus.IoError;
        }
        catch (UnauthorizedAccessException)
        {
            payload = null;
            return RegionReadStatus.IoError;
        }
        catch (StorageCorruptException)
        {
            payload = null;
            return RegionReadStatus.Corrupt;
        }
    }

    /// <summary>
    /// Writes a file unless it exists. One that is not in use was not read for a while and may be damaged, so it is compared
    /// before a manifest names it again.
    /// </summary>
    private void WriteContent(string path, byte[] envelope, bool inUse)
    {
        if (_fs.FileExists(path) && (inUse || envelope.AsSpan().SequenceEqual(_fs.ReadAllBytes(path)))) return;
        _fs.WriteAllBytesAtomic(path, envelope);
    }

    /// <summary>Copies one file through the file system abstraction (read, then atomic write).</summary>
    private void CopyFile(string source, string destination) =>
        _fs.WriteAllBytesAtomic(destination, _fs.ReadAllBytes(source));

    internal static string RegionFileName(RegionPos pos, ulong hash) =>
        "r." + pos.X.ToString(System.Globalization.CultureInfo.InvariantCulture) + "."
        + pos.Z.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + hash.ToString("x16") + ".rsr";

    internal static string GlobalFileName(string name, ulong hash) => name + "." + hash.ToString("x16") + ".rsg";

    private sealed class Batch(long revision)
    {
        public long Revision { get; } = revision;

        /// <summary>What was asked for, in order.</summary>
        public List<Func<WorldSnapshot>> Parts { get; } = new();

        /// <summary>All parts together. Writer thread only.</summary>
        public WorldSnapshot Snapshot { get; } = new();

        public List<TaskCompletionSource<long>> Waiters { get; } = new();
    }
}
