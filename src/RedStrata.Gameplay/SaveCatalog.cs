using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Storage;

namespace RedStrata.Gameplay;

/// <summary>A world in a <see cref="SaveCatalog"/>.</summary>
/// <param name="Directory">Save directory for <see cref="GameWorldOptions"/>.</param>
/// <param name="Name">Name to show.</param>
/// <param name="Seed">Seed for <see cref="GameWorldOptions"/>.</param>
/// <param name="LastPlayedUtc">When the world was created or last touched.</param>
public sealed record SavedWorld(string Directory, string Name, ulong Seed, DateTime LastPlayedUtc);

/// <summary>
/// The worlds of a player: one folder per world under a root, each with a small text file that names it. Reads no world
/// data, so a damaged save is still listed.
/// </summary>
public sealed class SaveCatalog
{
    private const int MaxWorlds = 200;
    private const int MaxFolders = 10_000;
    private const int MaxMarkerBytes = 1024;
    private const int MaxNameLength = 32;
    private const string DefaultName = "World";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _root;
    private readonly string _markerName;
    private readonly IFileSystem _files;
    private readonly Logger _log;

    /// <summary>Creates a catalog. Touches no files yet.</summary>
    /// <param name="root">Folder that holds the world folders. It may not exist yet.</param>
    /// <param name="markerName">File name of the marker inside a world folder.</param>
    /// <param name="files">Null selects the physical file system.</param>
    /// <param name="log">Receives skipped markers. Null disables logging.</param>
    public SaveCatalog(string root, string markerName = "world.txt", IFileSystem? files = null, Logger? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(markerName);
        if (Path.GetFileName(markerName) != markerName) throw new ArgumentException("The marker must be a file name.", nameof(markerName));
        _root = root;
        _markerName = markerName;
        _files = files ?? new PhysicalFileSystem();
        _log = log ?? Logger.None;
    }

    /// <summary>
    /// The worlds, newest first, at most 200. A folder without a marker is not a world. A marker that is broken, unreadable
    /// or longer than 1024 bytes is skipped and logged.
    /// </summary>
    public IReadOnlyList<SavedWorld> List()
    {
        var worlds = new List<SavedWorld>();
        try
        {
            int folders = 0;
            foreach (string directory in _files.EnumerateDirectories(_root))
            {
                if (++folders > MaxFolders)
                {
                    _log.Warn("The save folder has more than " + MaxFolders + " folders; the rest is not listed.");
                    break;
                }

                if (TryRead(directory, out SavedWorld? world)) worlds.Add(world!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn("The save folder cannot be listed completely.", ex);
        }

        worlds.Sort(static (a, b) =>
        {
            int order = b.LastPlayedUtc.CompareTo(a.LastPlayedUtc);
            return order != 0 ? order : string.CompareOrdinal(a.Directory, b.Directory);
        });
        if (worlds.Count > MaxWorlds) worlds.RemoveRange(MaxWorlds, worlds.Count - MaxWorlds);
        return worlds;
    }

    /// <summary>
    /// Makes a folder for a new world. Open the world with the returned directory and seed. Two worlds may have the same
    /// name and seed.
    /// </summary>
    /// <param name="name">Any text. Control characters are removed, and it is cut to 32 characters; "World" if nothing is left.</param>
    /// <param name="seed">World seed.</param>
    /// <exception cref="IOException">The folder or its marker cannot be written.</exception>
    public SavedWorld Create(string name, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(name);
        string clean = CleanName(name);
        string folder = FolderName(clean) + "-" + seed.ToString(CultureInfo.InvariantCulture);
        try
        {
            string directory = Path.Combine(_root, folder);
            for (int copy = 2; _files.DirectoryExists(directory) || _files.FileExists(directory); copy++)
            {
                directory = Path.Combine(_root, folder + "-" + copy.ToString(CultureInfo.InvariantCulture));
            }

            var world = new SavedWorld(directory, clean, seed, DateTime.UtcNow);
            _files.CreateDirectory(directory);
            Write(world, []);
            return world;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("The world folder cannot be written.", ex);
        }
    }

    /// <summary>Records that the world is played now. A failure is only logged: it must not stop the game.</summary>
    public void Touch(SavedWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        try
        {
            // Lines of other versions or of the game itself stay.
            var others = new List<string>();
            if (_files.TryReadSmall(MarkerOf(world.Directory), MaxMarkerBytes, out byte[] bytes) && TryDecode(bytes, out string text))
            {
                foreach (string line in text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0 && !IsKey(trimmed, "name=") && !IsKey(trimmed, "seed=") && !IsKey(trimmed, "played=")) others.Add(trimmed);
                }
            }

            Write(world with { Name = CleanName(world.Name), LastPlayedUtc = DateTime.UtcNow }, others);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn("The last played time of \"" + world.Name + "\" cannot be written.", ex);
        }
    }

    /// <summary>
    /// The complete copies of a world, oldest first. The engine makes one before it upgrades a world to a new save format and
    /// before each <see cref="Restore"/>, and keeps the newest two of these. A folder that cannot be read has none.
    /// </summary>
    public IReadOnlyList<WorldBackup> Backups(SavedWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        try
        {
            return WorldDirectory.Backups(_files, world.Directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn("The copies of \"" + world.Name + "\" cannot be listed.", ex);
            return [];
        }
    }

    /// <summary>
    /// Puts a world back to one of its copies. The world must be closed. Its current state becomes a copy first, so this can
    /// be undone, and the disk needs room for that. Name and seed stay.
    /// </summary>
    /// <param name="world">World to change.</param>
    /// <param name="backup">One of <see cref="Backups"/>.</param>
    /// <param name="progress">Receives the finished part, 0 to 1, on the calling thread.</param>
    /// <returns>Damaged files in the copy. Damaged regions open as such, see <see cref="GameWorld.DamagedRegions"/>.</returns>
    /// <exception cref="WorldOpenException">The world is open, the copy is damaged, or the storage refuses, for example without enough space.</exception>
    public int Restore(SavedWorld world, WorldBackup backup, Action<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentException.ThrowIfNullOrEmpty(backup.Name, nameof(backup));
        try
        {
            return WorldDirectory.Restore(_files, world.Directory, backup.Name, null, progress);
        }
        catch (Exception ex) when (WorldOpenException.From(ex) is { } known)
        {
            throw known;
        }
    }

    private string MarkerOf(string directory) => Path.Combine(directory, _markerName);

    private void Write(SavedWorld world, List<string> others)
    {
        string text = "name=" + world.Name + "\nseed=" + world.Seed.ToString(CultureInfo.InvariantCulture)
            + "\nplayed=" + world.LastPlayedUtc.ToString("O", CultureInfo.InvariantCulture) + "\n";
        foreach (string line in others)
        {
            string longer = text + line + "\n";
            if (Utf8.GetByteCount(longer) <= MaxMarkerBytes) text = longer;
        }

        _files.WriteAllBytesAtomic(MarkerOf(world.Directory), Utf8.GetBytes(text));
    }

    private bool TryRead(string directory, out SavedWorld? world)
    {
        world = null;
        string marker = MarkerOf(directory);
        if (!_files.FileExists(marker)) return false;
        if (!_files.TryReadSmall(marker, MaxMarkerBytes, out byte[] bytes)) return Skip(marker, "it cannot be read or is longer than 1024 bytes");
        if (!TryDecode(bytes, out string text)) return Skip(marker, "it is not UTF-8 text");

        string? name = null;
        ulong? seed = null;
        DateTime? played = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (IsKey(line, "name="))
            {
                name = CleanName(line[5..]);
            }
            else if (IsKey(line, "seed="))
            {
                seed = ulong.TryParse(line.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out ulong value) ? value : null;
            }
            else if (IsKey(line, "played=") && DateTime.TryParseExact(line.AsSpan(7), "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTime time))
            {
                played = time.ToUniversalTime();
            }
        }

        if (name is null || seed is null) return Skip(marker, "it has no name or no valid seed");
        try
        {
            world = new SavedWorld(directory, name, seed.Value, played ?? _files.GetLastWriteTimeUtc(marker));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Skip(marker, "its time cannot be read");
        }
    }

    private bool Skip(string marker, string reason)
    {
        _log.Warn("World marker " + marker + " is skipped: " + reason + ".");
        return false;
    }

    private static bool IsKey(string line, string key) => line.StartsWith(key, StringComparison.Ordinal);

    private static bool TryDecode(byte[] bytes, out string text)
    {
        ReadOnlySpan<byte> content = bytes;
        if (content.StartsWith("\uFEFF"u8)) content = content[3..]; // written by a text editor
        try
        {
            text = Utf8.GetString(content);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = "";
            return false;
        }
    }

    /// <summary>Drops control characters, line separators and halves of surrogate pairs, trims, and cuts between characters.</summary>
    private static string CleanName(string name)
    {
        var clean = new StringBuilder(MaxNameLength);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool pair = i + 1 < name.Length && char.IsSurrogatePair(c, name[i + 1]);
            if (char.IsControl(c) || c is '\u2028' or '\u2029' || (char.IsSurrogate(c) && !pair)) continue;
            if (clean.Length == 0 && char.IsWhiteSpace(c)) continue;
            if (clean.Length + (pair ? 2 : 1) > MaxNameLength) break;
            clean.Append(c);
            if (pair) clean.Append(name[++i]);
        }

        string result = clean.ToString().TrimEnd();
        return result.Length == 0 ? DefaultName : result;
    }

    /// <summary>
    /// Folder name part in lower case ASCII letters and digits, so that it works on every file system. The seed that
    /// follows keeps it apart from names that Windows reserves.
    /// </summary>
    private static string FolderName(string name)
    {
        var folder = new StringBuilder(MaxNameLength);
        foreach (char c in name)
        {
            if (char.IsAsciiLetterOrDigit(c)) folder.Append(char.ToLowerInvariant(c));
            else if (folder.Length > 0 && folder[^1] != '-') folder.Append('-');
        }

        string result = folder.ToString().TrimEnd('-');
        return result.Length == 0 ? "world" : result;
    }
}
