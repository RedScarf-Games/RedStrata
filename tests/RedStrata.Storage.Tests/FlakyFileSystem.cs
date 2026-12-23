using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;

namespace RedStrata.Storage.Tests;

/// <summary>
/// Wraps a file system and fails the first N reads and writes whose path contains a marker,
/// simulating transient IO errors. Other paths pass straight through.
/// </summary>
internal sealed class FlakyFileSystem(IFileSystem inner, string pathMarker, int failReads = 0, int failWrites = 0) : IFileSystem
{
    private int _readsLeft = failReads;
    private int _writesLeft = failWrites;

    public int FailedReads { get; private set; }
    public int FailedWrites { get; private set; }

    public void FailNextWrites(int count) => _writesLeft = count;

    public bool FileExists(string path) => inner.FileExists(path);
    public bool DirectoryExists(string path) => inner.DirectoryExists(path);
    public void CreateDirectory(string path) => inner.CreateDirectory(path);
    public Stream OpenRead(string path) => inner.OpenRead(path);

    public byte[] ReadAllBytes(string path)
    {
        if (_readsLeft > 0 && path.Contains(pathMarker, StringComparison.Ordinal))
        {
            _readsLeft--;
            FailedReads++;
            throw new IOException("simulated transient read failure");
        }

        return inner.ReadAllBytes(path);
    }

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data)
    {
        if (_writesLeft > 0 && path.Contains(pathMarker, StringComparison.Ordinal))
        {
            _writesLeft--;
            FailedWrites++;
            throw new IOException("simulated transient write failure");
        }

        inner.WriteAllBytesAtomic(path, data);
    }

    public void Delete(string path) => inner.Delete(path);
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) =>
        inner.EnumerateFiles(directory, pattern, recursive);
    public long GetLength(string path) => inner.GetLength(path);
    public DateTime GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);
    public IReadOnlyFileView Map(string path) => inner.Map(path);
}
