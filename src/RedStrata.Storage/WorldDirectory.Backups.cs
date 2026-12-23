using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;

namespace RedStrata.Storage;

/// <summary>A complete copy of a world in its <c>backups</c> folder.</summary>
/// <param name="Name">Folder name. Names sort by age.</param>
/// <param name="CreatedUtc">When the copy was finished.</param>
/// <param name="Bytes">Size of its files.</param>
/// <param name="Automatic">Made before an upgrade or a restore. Only the newest of these are kept.</param>
public readonly record struct WorldBackup(string Name, DateTime CreatedUtc, long Bytes, bool Automatic);

public sealed partial class WorldDirectory
{
    /// <summary>Automatic copies that are kept.</summary>
    public const int AutomaticBackups = 2;

    private const string BackupsName = "backups";
    private const string AutomaticSuffix = ".auto";

    /// <summary>Free space beyond the files themselves: manifests, rounding of the disk and the commit that follows.</summary>
    private const long SpareBytes = 1 << 20;

    /// <summary>
    /// Copies the current manifest and every file it names into <c>backups/&lt;timestamp&gt;</c>. The manifest is written last, so
    /// a folder without one is an unfinished copy and does not count. A file that is damaged already is copied as it is.
    /// </summary>
    /// <param name="automatic">Marks the copy as automatic and deletes all but the newest <see cref="AutomaticBackups"/> of these.</param>
    /// <param name="progress">Receives the finished part, 0 to 1, after each file, on the calling thread.</param>
    /// <returns>Full path of the copy.</returns>
    /// <exception cref="IOException">There is not enough free space, or a file cannot be read or written. The world is unchanged.</exception>
    public string Backup(bool automatic = false, Action<double>? progress = null)
    {
        lock (_fileLock)
        {
            string dir = CopyTo(_fs, _root, _current, automatic, progress);
            if (automatic) Prune(_fs, _root, null);
            return dir;
        }
    }

    /// <summary>The complete copies of a world, oldest first. The world may be open.</summary>
    /// <param name="fs">File system that holds the world.</param>
    /// <param name="root">World folder.</param>
    public static List<WorldBackup> Backups(IFileSystem fs, string root)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentException.ThrowIfNullOrEmpty(root);
        var found = new List<WorldBackup>();
        foreach (string dir in BackupFolders(fs, Path.GetFullPath(root)))
        {
            string manifest = Path.Combine(dir, ManifestName);
            if (ReadOptional(fs, manifest) is not { } state) continue;
            string name = Path.GetFileName(dir);
            found.Add(new WorldBackup(name, fs.GetLastWriteTimeUtc(manifest), state.Bytes, name.EndsWith(AutomaticSuffix, StringComparison.Ordinal)));
        }

        return found;
    }

    /// <summary>
    /// Puts a world back to one of its copies. The world must be closed. Its current state, or the one before when the newest
    /// manifest is lost, is copied first. When both are lost, the files go to the <c>quarantine</c> folder at the next open. The
    /// switch is one atomic write: a crash before it leaves the current state.
    /// </summary>
    /// <param name="fs">File system that holds the world.</param>
    /// <param name="root">World folder.</param>
    /// <param name="backup">Name of the copy, see <see cref="Backups"/>.</param>
    /// <param name="acquireLock">Lock provider, as for <see cref="Open(IFileSystem, string, Func{string, IWorldLock}?)"/>.</param>
    /// <param name="progress">Receives the finished part, 0 to 1, on the calling thread.</param>
    /// <returns>Damaged files in the copy. Their regions open as damaged regions.</returns>
    /// <exception cref="WorldLockedException">The world is open.</exception>
    /// <exception cref="DirectoryNotFoundException">There is no such copy.</exception>
    /// <exception cref="StorageCorruptException">The manifest of the copy is damaged, or it belongs to another world.</exception>
    /// <exception cref="StorageVersionException">The current state is of a newer format, so it cannot be copied.</exception>
    /// <exception cref="IOException">There is not enough free space, or a file cannot be read or written.</exception>
    public static int Restore(IFileSystem fs, string root, string backup, Func<string, IWorldLock>? acquireLock = null, Action<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(backup);
        string full = Path.GetFullPath(root);
        string source = Path.Combine(full, BackupsName, backup);
        string manifestPath = Path.Combine(source, ManifestName);
        if (backup != Path.GetFileName(backup) || backup is "." or ".." || !fs.FileExists(manifestPath))
        {
            throw new DirectoryNotFoundException("The world has no copy \"" + backup + "\".");
        }

        using IWorldLock worldLock = (acquireLock ?? (static p => FileWorldLock.Acquire(p)))(Path.Combine(full, "world.lock"));
        byte[] manifest = fs.ReadAllBytes(manifestPath);
        var state = new Generation(ManifestCodec.Decode(manifest));
        Generation? current = ReadUndamaged(fs, Path.Combine(full, ManifestName)) ?? ReadUndamaged(fs, Path.Combine(full, PreviousName));
        if (current is not null && current.Manifest.WorldId != state.Manifest.WorldId)
        {
            throw new StorageCorruptException("The copy \"" + backup + "\" belongs to another world.");
        }

        long missing = 0;
        foreach ((string folder, string name, _, long size) in state.Files())
        {
            if (current is null || !current.Names(folder, name)) missing += size;
        }

        RequireSpace(fs, full, missing + (current?.Bytes ?? 0), "Going back to the copy");
        if (current is not null) CopyTo(fs, full, current, automatic: true, progress is null ? null : p => progress(p / 2));

        int damaged = 0;
        long done = 0;
        foreach ((string folder, string name, ulong hash, long size) in state.Files())
        {
            // A file that did not change since the copy is still there, and then the one in the copy may be damaged or missing.
            string from = Path.Combine(source, folder, name);
            string to = Path.Combine(full, folder, name);
            byte[]? there = fs.FileExists(to) ? fs.ReadAllBytes(to) : null;
            if (!IsIntact(there))
            {
                byte[]? bytes = fs.FileExists(from) ? fs.ReadAllBytes(from) : null;
                bool intact = IsIntact(bytes);
                if (!intact) damaged++;
                if (bytes is not null && (intact || there is null)) fs.WriteAllBytesAtomic(to, bytes);
            }

            bool IsIntact(byte[]? bytes) => bytes is not null && bytes.Length == size && XxHash64.Compute(bytes) == hash;

            done += size;
            progress?.Invoke(0.5 + (0.5 * done / Math.Max(state.Bytes, 1)));
        }

        fs.WriteAllBytesAtomic(Path.Combine(full, ManifestName), manifest);
        Try(() => fs.Delete(Path.Combine(full, PreviousName)));
        if (current is not null)
        {
            // All of these are in the copy made above.
            foreach ((string folder, string name, _, _) in current.Files())
            {
                if (!state.Names(folder, name)) Try(() => fs.Delete(Path.Combine(full, folder, name)));
            }
        }

        Prune(fs, full, backup);
        return damaged;
    }

    /// <summary>A manifest, or null when it is missing or damaged. One that cannot be read right now, or is newer, is an error.</summary>
    private static Generation? ReadUndamaged(IFileSystem fs, string path)
    {
        if (!fs.FileExists(path)) return null;
        try
        {
            return new Generation(ManifestCodec.Decode(fs.ReadAllBytes(path)));
        }
        catch (StorageCorruptException)
        {
            return null;
        }
    }

    private static string CopyTo(IFileSystem fs, string root, Generation state, bool automatic, Action<double>? progress)
    {
        RequireSpace(fs, root, state.Bytes, "The copy of the world");
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string suffix = automatic ? AutomaticSuffix : "";
        string dir = Path.Combine(root, BackupsName, stamp + suffix);
        for (int n = 1; fs.DirectoryExists(dir); n++)
        {
            dir = Path.Combine(root, BackupsName, stamp + "-" + n.ToString(CultureInfo.InvariantCulture) + suffix);
        }

        fs.CreateDirectory(Path.Combine(dir, "regions"));
        fs.CreateDirectory(Path.Combine(dir, "globals"));
        long done = 0;
        foreach ((string folder, string name, _, long size) in state.Files())
        {
            string from = Path.Combine(root, folder, name);
            if (fs.FileExists(from)) CopyVerified(fs, from, Path.Combine(dir, folder, name)); // a lost file is a damaged region already
            done += size;
            progress?.Invoke((double)done / Math.Max(state.Bytes, 1));
        }

        fs.WriteAllBytesAtomic(Path.Combine(dir, ManifestName), ManifestCodec.Encode(state.Manifest));
        return dir;
    }

    private static void CopyVerified(IFileSystem fs, string from, string to)
    {
        byte[] bytes = fs.ReadAllBytes(from);
        fs.WriteAllBytesAtomic(to, bytes);
        if (!bytes.AsSpan().SequenceEqual(fs.ReadAllBytes(to))) throw new IOException("The copy of " + Path.GetFileName(from) + " differs from the file.");
    }

    private static void RequireSpace(IFileSystem fs, string root, long bytes, string what)
    {
        long needed = bytes + SpareBytes;
        if (fs.AvailableBytes(root) is not { } free || free >= needed) return;
        throw new IOException(what + " needs " + Megabytes(needed) + " MB of free space, but only " + Megabytes(free) + " MB are free.");

        static string Megabytes(long n) => (n / 1e6).ToString("0.0", CultureInfo.InvariantCulture);
    }

    /// <summary>Deletes automatic copies beyond the newest ones, and unfinished copies. A file that cannot be deleted stays.</summary>
    private static void Prune(IFileSystem fs, string root, string? keep)
    {
        List<string> folders = BackupFolders(fs, root);
        int complete = 0;
        for (int i = folders.Count - 1; i >= 0; i--)
        {
            string dir = folders[i];
            string manifest = Path.Combine(dir, ManifestName);
            bool finished = fs.FileExists(manifest);
            if (finished && (!dir.EndsWith(AutomaticSuffix, StringComparison.Ordinal) || Path.GetFileName(dir) == keep || complete++ < AutomaticBackups))
            {
                continue;
            }

            if (finished && !Try(() => fs.Delete(manifest))) continue; // the manifest first, so that a half deleted copy does not count
            foreach (string part in new[] { "regions", "globals" })
            {
                foreach (string file in new List<string>(fs.EnumerateFiles(Path.Combine(dir, part)))) Try(() => fs.Delete(file));
            }
        }
    }

    private static List<string> BackupFolders(IFileSystem fs, string root)
    {
        var folders = new List<string>();
        try
        {
            folders.AddRange(fs.EnumerateDirectories(Path.Combine(root, BackupsName)));
        }
        catch (NotSupportedException)
        {
            // A file system that cannot list folders keeps every copy.
        }

        folders.Sort(string.CompareOrdinal);
        return folders;
    }
}
