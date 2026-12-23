using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Storage;

public sealed partial class WorldDirectory
{
    private const string PreviousName = "manifest.prev.rsm";
    private const string QuarantineName = "quarantine";

    /// <summary>Quarantine may hold this much, or as much as the world itself when that is more.</summary>
    private const long QuarantineBytes = 64L << 20;
    private const int QuarantineFiles = 4096;

    /// <summary>Files of generations that are gone. Deleted after the next commit unless a kept generation names them again.</summary>
    private readonly HashSet<(RegionPos Pos, ulong Hash)> _staleRegions = new();
    private readonly HashSet<(string Name, ulong Hash)> _staleGlobals = new();

    /// <summary>
    /// True when the manifest was missing or damaged and the one before it was used, so the newest commit is lost. The files
    /// that only the lost manifest named are in the <c>quarantine</c> folder.
    /// </summary>
    public bool UsedPreviousManifest { get; private init; }

    /// <summary>Files without a manifest entry that opening moved to the <c>quarantine</c> folder.</summary>
    public int QuarantinedFiles { get; private set; }

    /// <summary>Files that opening deleted because the <c>quarantine</c> folder was full. The oldest go first.</summary>
    public int DiscardedFiles { get; private set; }

    /// <summary>
    /// Finds the state to open. Falls back to the previous manifest only when all of its files exist, and never takes a folder
    /// with world files for a new world.
    /// </summary>
    private static (Generation Current, Generation? Previous, bool Fallback) LoadGenerations(IFileSystem fs, string root)
    {
        string path = Path.Combine(root, ManifestName);
        string previousPath = Path.Combine(root, PreviousName);
        byte[]? damaged = null;
        StorageCorruptException? error = null;
        if (fs.FileExists(path))
        {
            byte[] bytes = fs.ReadAllBytes(path);
            try
            {
                var current = new Generation(ManifestCodec.Decode(bytes));
                Generation? older = ReadOptional(fs, previousPath);
                bool same = older?.Manifest.WorldId == current.Manifest.WorldId && older.Manifest.Format == current.Manifest.Format;
                if (older is not null && !same) Try(() => fs.Delete(previousPath)); // nothing may ever fall back to it
                return (current, same ? older : null, false);
            }
            catch (StorageCorruptException ex)
            {
                damaged = bytes;
                error = ex;
            }
        }

        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in fs.EnumerateFiles(Path.Combine(root, "regions"), "*.rsr")) files.Add(Path.GetFileName(file));
        foreach (string file in fs.EnumerateFiles(Path.Combine(root, "globals"), "*.rsg")) files.Add(Path.GetFileName(file));

        string reason = "there is no " + PreviousName;
        if (fs.FileExists(previousPath))
        {
            try
            {
                var previous = new Generation(ManifestCodec.Decode(fs.ReadAllBytes(previousPath)));
                if (previous.IsComplete(files))
                {
                    if (damaged is not null)
                    {
                        string name = "manifest." + XxHash64.Compute(damaged).ToString("x16") + ".rsm";
                        fs.CreateDirectory(Path.Combine(root, QuarantineName));
                        fs.WriteAllBytesAtomic(Path.Combine(root, QuarantineName, name), damaged);
                    }

                    fs.WriteAllBytesAtomic(path, ManifestCodec.Encode(previous.Manifest));
                    return (previous, previous, true);
                }

                reason = "files that " + PreviousName + " names are missing";
            }
            catch (StorageCorruptException)
            {
                reason = PreviousName + " is damaged too";
            }
        }
        else if (error is null && files.Count == 0)
        {
            var created = new WorldManifest(Guid.NewGuid(), 0, [], [], [], []);
            fs.WriteAllBytesAtomic(path, ManifestCodec.Encode(created));
            return (new Generation(created), null, false);
        }

        string message = ManifestName + " is " + (error is null ? "missing" : "damaged") + " and " + reason
            + ". The " + files.Count + " region and data files in the folder were not changed; restore the manifest or a backup.";
        throw error is null ? new StorageCorruptException(message) : new StorageCorruptException(message, error);
    }

    /// <summary>The previous generation beside a good manifest. Nothing depends on it, so any failure only means that there is none.</summary>
    private static Generation? ReadOptional(IFileSystem fs, string path)
    {
        try
        {
            return fs.FileExists(path) ? new Generation(ManifestCodec.Decode(fs.ReadAllBytes(path))) : null;
        }
        catch (Exception e) when (e is StorageCorruptException or StorageVersionException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Moves files that no kept generation names to the quarantine folder and deletes temporary files. The newest files stay
    /// within the limits. A file that cannot be moved stays where it is until the next open.
    /// </summary>
    private void PutUnknownFilesAside(long maxBytes, int maxFiles)
    {
        var live = new HashSet<string>(StringComparer.Ordinal);
        _current.AddFileNames(live);
        _previous?.AddFileNames(live);

        var items = new List<(string Path, DateTime Written, long Length, bool Unknown)>();
        Collect("regions", "*.rsr", live, items);
        Collect("globals", "*.rsg", live, items);
        bool any = items.Count > 0;
        string quarantine = Path.Combine(_root, QuarantineName);
        Collect(QuarantineName, "*", null, items);
        items.Sort(static (a, b) => a.Written != b.Written ? b.Written.CompareTo(a.Written) : string.CompareOrdinal(a.Path, b.Path));

        if (any) Try(() => _fs.CreateDirectory(quarantine));
        long bytes = 0;
        int count = 0;
        foreach ((string path, _, long length, bool unknown) in items)
        {
            if (count >= maxFiles || length > maxBytes - bytes)
            {
                if (Try(() => _fs.Delete(path))) DiscardedFiles++;
                continue;
            }

            count++;
            bytes += length;
            if (!unknown) continue;
            bool moved = Try(() =>
            {
                CopyFile(path, Path.Combine(quarantine, Path.GetFileName(path)));
                _fs.Delete(path);
            });
            if (moved) QuarantinedFiles++;
        }

        foreach (string dir in new[] { _root, Path.Combine(_root, "regions"), Path.Combine(_root, "globals"), quarantine })
        {
            foreach (string file in new List<string>(_fs.EnumerateFiles(dir, "*.tmp-*"))) Try(() => _fs.Delete(file));
        }
    }

    private void Collect(string folder, string pattern, HashSet<string>? live, List<(string Path, DateTime Written, long Length, bool Unknown)> items)
    {
        foreach (string file in _fs.EnumerateFiles(Path.Combine(_root, folder), pattern))
        {
            if (live is not null && live.Contains(Path.GetFileName(file))) continue;
            Try(() => items.Add((file, _fs.GetLastWriteTimeUtc(file), _fs.GetLength(file), live is not null)));
        }
    }

    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Makes the current generation the previous one, on disk and in memory. A state without regions is skipped: falling back
    /// to it would show an empty world. Runs on the writer thread.
    /// </summary>
    private void KeepCurrentGeneration()
    {
        if (_current.Manifest.Regions.Length == 0 || ReferenceEquals(_previous, _current)) return;
        _fs.WriteAllBytesAtomic(Path.Combine(_root, PreviousName), ManifestCodec.Encode(_current.Manifest));
        if (_previous is not null) MarkStale(_previous, _current);
        _previous = _current;
    }

    /// <summary>
    /// Forgets the generation before an upgrade. Its regions could be read, but falling back to it would repeat the upgrade
    /// with the content of the game as it is then. A file that cannot be deleted fails the commit, before anything has changed,
    /// so the host tries it again. Runs on the writer thread.
    /// </summary>
    private void DropPreviousGeneration()
    {
        _fs.Delete(Path.Combine(_root, PreviousName));
        if (_previous is not null) MarkStale(_previous, _current);
        _previous = null;
    }

    /// <summary>Notes the files of <paramref name="old"/> that <paramref name="next"/> does not name.</summary>
    private void MarkStale(Generation old, Generation next)
    {
        foreach (RegionEntry e in old.Manifest.Regions)
        {
            if (!next.Names(e.Pos, e.Hash)) _staleRegions.Add((e.Pos, e.Hash));
        }

        foreach (GlobalEntry g in old.Manifest.Globals)
        {
            if (!next.Names(g.Name, g.Hash)) _staleGlobals.Add((g.Name, g.Hash));
        }
    }

    /// <summary>Deletes stale files. One that is locked is tried again after the next commit. Runs on the writer thread.</summary>
    private void DeleteStaleFiles()
    {
        _staleRegions.RemoveWhere(f => _current.Names(f.Pos, f.Hash) || (_previous?.Names(f.Pos, f.Hash) ?? false)
            || Try(() => _fs.Delete(Path.Combine(_root, "regions", RegionFileName(f.Pos, f.Hash)))));
        _staleGlobals.RemoveWhere(f => _current.Names(f.Name, f.Hash) || (_previous?.Names(f.Name, f.Hash) ?? false)
            || Try(() => _fs.Delete(Path.Combine(_root, "globals", GlobalFileName(f.Name, f.Hash)))));
    }

    /// <summary>A manifest with lookup by region and by name.</summary>
    private sealed class Generation
    {
        public readonly WorldManifest Manifest;
        public readonly Dictionary<RegionPos, RegionEntry> Regions;
        public readonly Dictionary<string, GlobalEntry> Globals;
        private HashSet<string>? _files;

        public Generation(WorldManifest manifest)
        {
            Manifest = manifest;
            Regions = new Dictionary<RegionPos, RegionEntry>(manifest.Regions.Length);
            foreach (RegionEntry e in manifest.Regions) Regions[e.Pos] = e;
            Globals = new Dictionary<string, GlobalEntry>(manifest.Globals.Length, StringComparer.Ordinal);
            foreach (GlobalEntry g in manifest.Globals) Globals[g.Name] = g;
        }

        /// <summary>Size of all files.</summary>
        public long Bytes
        {
            get
            {
                long sum = 0;
                foreach (RegionEntry e in Manifest.Regions) sum += e.Size;
                foreach (GlobalEntry g in Manifest.Globals) sum += g.Size;
                return sum;
            }
        }

        public bool Names(RegionPos pos, ulong hash) => Regions.TryGetValue(pos, out RegionEntry e) && e.Hash == hash;

        public bool Names(string name, ulong hash) => Globals.TryGetValue(name, out GlobalEntry g) && g.Hash == hash;

        public bool Names(string folder, string file) => (_files ??= new HashSet<string>(FileKeys(), StringComparer.Ordinal)).Contains(folder + "/" + file);

        /// <summary>Folder, name, hash and size of every file.</summary>
        public IEnumerable<(string Folder, string Name, ulong Hash, long Size)> Files()
        {
            foreach (GlobalEntry g in Manifest.Globals) yield return ("globals", GlobalFileName(g.Name, g.Hash), g.Hash, g.Size);
            foreach (RegionEntry e in Manifest.Regions) yield return ("regions", RegionFileName(e.Pos, e.Hash), e.Hash, e.Size);
        }

        private IEnumerable<string> FileKeys()
        {
            foreach ((string folder, string name, _, _) in Files()) yield return folder + "/" + name;
        }

        public void AddFileNames(HashSet<string> names)
        {
            foreach (RegionEntry e in Manifest.Regions) names.Add(RegionFileName(e.Pos, e.Hash));
            foreach (GlobalEntry g in Manifest.Globals) names.Add(GlobalFileName(g.Name, g.Hash));
        }

        public bool IsComplete(HashSet<string> files)
        {
            foreach (RegionEntry e in Manifest.Regions)
            {
                if (!files.Contains(RegionFileName(e.Pos, e.Hash))) return false;
            }

            foreach (GlobalEntry g in Manifest.Globals)
            {
                if (!files.Contains(GlobalFileName(g.Name, g.Hash))) return false;
            }

            return true;
        }
    }
}
