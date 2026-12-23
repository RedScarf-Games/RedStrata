using System;
using System.Collections.Generic;
using System.IO;

namespace RedStrata.Core.IO;

/// <summary>
/// Read-only view of one folder, for the files shipped with a game. Paths are relative to it and use '/'; the empty path is the folder
/// itself. A path that has a root, leaves the folder or would mean something else on another system throws <see cref="ArgumentException"/>.
/// Members that write throw <see cref="NotSupportedException"/>. The folder may be missing: it then reads as empty.
/// </summary>
public sealed class ReadOnlyFolder : IFileSystem
{
    private readonly PhysicalFileSystem _files = new();
    private readonly string _root;

    public ReadOnlyFolder(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    public bool FileExists(string path) => _files.FileExists(Resolve(path));

    public bool DirectoryExists(string path) => _files.DirectoryExists(Resolve(path));

    public Stream OpenRead(string path) => _files.OpenRead(Resolve(path));

    public byte[] ReadAllBytes(string path) => _files.ReadAllBytes(Resolve(path));

    public long GetLength(string path) => _files.GetLength(Resolve(path));

    public DateTime GetLastWriteTimeUtc(string path) => _files.GetLastWriteTimeUtc(Resolve(path));

    public IReadOnlyFileView Map(string path) => _files.Map(Resolve(path));

    /// <summary>The results are paths for this file system. The pattern applies to file names and must not contain a folder.</summary>
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        if (pattern.AsSpan().ContainsAny('/', '\\', ':') || pattern == "..")
        {
            throw new ArgumentException($"'{pattern}' is not a pattern for file names.", nameof(pattern));
        }

        return ToRelative(_files.EnumerateFiles(Resolve(directory), pattern, recursive));
    }

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateDirectories(string directory) => ToRelative(_files.EnumerateDirectories(Resolve(directory)));

    public void CreateDirectory(string path) => throw ReadOnly();

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data) => throw ReadOnly();

    public void Delete(string path) => throw ReadOnly();

    private static NotSupportedException ReadOnly() => new("This folder is read-only.");

    private string Resolve(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
        {
            return _root;
        }

        // The colon covers drives and the alternate streams of NTFS.
        bool valid = !path.AsSpan().ContainsAny('\\', ':', '\0');
        foreach (Range part in path.AsSpan().Split('/'))
        {
            // No empty part, "." or "..". Windows drops dots and spaces at the end of a name, so other such names are refused too.
            ReadOnlySpan<char> name = path.AsSpan(part);
            valid &= name.Length > 0 && name[^1] is not ('.' or ' ');
        }

        return valid
            ? Path.Combine(_root, path)
            : throw new ArgumentException($"'{path}' is not a relative path with '/' inside the folder.", nameof(path));
    }

    private IEnumerable<string> ToRelative(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            yield return Path.GetRelativePath(_root, path).Replace(Path.DirectorySeparatorChar, '/');
        }
    }
}
