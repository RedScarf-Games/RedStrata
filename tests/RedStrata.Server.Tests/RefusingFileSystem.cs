using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;

namespace RedStrata.Server.Tests;

/// <summary>A physical file system that refuses to write chosen files.</summary>
internal sealed class RefusingFileSystem : IFileSystem
{
    private readonly PhysicalFileSystem _inner = new();

    /// <summary>True for a path that cannot be written; null writes everything.</summary>
    public Func<string, bool>? Refuse { get; set; }

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data)
    {
        if (Refuse?.Invoke(path) == true) throw new IOException("test: cannot write");
        _inner.WriteAllBytesAtomic(path, data);
    }

    public bool FileExists(string path) => _inner.FileExists(path);
    public bool DirectoryExists(string path) => _inner.DirectoryExists(path);
    public void CreateDirectory(string path) => _inner.CreateDirectory(path);
    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public byte[] ReadAllBytes(string path) => _inner.ReadAllBytes(path);
    public void Delete(string path) => _inner.Delete(path);
    public long GetLength(string path) => _inner.GetLength(path);
    public DateTime GetLastWriteTimeUtc(string path) => _inner.GetLastWriteTimeUtc(path);
    public IReadOnlyFileView Map(string path) => _inner.Map(path);
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) =>
        _inner.EnumerateFiles(directory, pattern, recursive);
}
