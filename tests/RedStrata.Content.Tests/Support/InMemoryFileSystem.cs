using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;

namespace RedStrata.Content.Tests.Support;

/// <summary>Dictionary-backed <see cref="IFileSystem"/> used to exercise content loading without disk access.</summary>
public sealed class InMemoryFileSystem : IFileSystem
{
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds or replaces a UTF-8 text file.</summary>
    public void Put(string path, string text) => _files[Normalize(path)] = System.Text.Encoding.UTF8.GetBytes(text);

    /// <summary>Adds or replaces a binary file.</summary>
    public void PutBytes(string path, byte[] data) => _files[Normalize(path)] = data;

    /// <summary>Returns true when a file exists at the path.</summary>
    public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

    /// <summary>Returns true when a directory exists (explicitly created or implied by a file).</summary>
    public bool DirectoryExists(string path)
    {
        string dir = Normalize(path);
        if (_dirs.Contains(dir)) return true;
        string prefix = dir + "/";
        foreach (string key in _files.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Records a directory.</summary>
    public void CreateDirectory(string path) => _dirs.Add(Normalize(path));

    /// <summary>Opens a file as a read-only stream.</summary>
    public Stream OpenRead(string path) => new MemoryStream(ReadAllBytes(path), writable: false);

    /// <summary>Reads the full file contents.</summary>
    public byte[] ReadAllBytes(string path)
    {
        if (!_files.TryGetValue(Normalize(path), out byte[]? data))
            throw new FileNotFoundException(path);
        return (byte[])data.Clone();
    }

    /// <summary>Stores the data, replacing any existing file.</summary>
    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data) =>
        _files[Normalize(path)] = data.ToArray();

    /// <summary>Removes a file if present.</summary>
    public void Delete(string path) => _files.Remove(Normalize(path));

    /// <summary>Lists files under a directory, matching a simple "*" or "*.ext" pattern.</summary>
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false)
    {
        string dir = Normalize(directory);
        string prefix = dir + "/";
        var result = new List<string>();
        foreach (string key in _files.Keys)
        {
            if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string rest = key.Substring(prefix.Length);
            if (!recursive && rest.Contains('/')) continue;
            string name = rest.Substring(rest.LastIndexOf('/') + 1);
            if (!Matches(name, pattern)) continue;
            result.Add(key);
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <summary>Returns the file length in bytes.</summary>
    public long GetLength(string path) => ReadAllBytes(path).LongLength;

    /// <summary>Returns a fixed timestamp; the in-memory store does not track times.</summary>
    public DateTime GetLastWriteTimeUtc(string path) => DateTime.UnixEpoch;

    /// <summary>Returns a view over the file contents.</summary>
    public IReadOnlyFileView Map(string path) => new ArrayFileView(ReadAllBytes(path));

    private static bool Matches(string name, string pattern)
    {
        if (pattern == "*" || pattern.Length == 0) return true;
        if (pattern.StartsWith("*", StringComparison.Ordinal))
            return name.EndsWith(pattern.Substring(1), StringComparison.OrdinalIgnoreCase);
        return string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');
}
