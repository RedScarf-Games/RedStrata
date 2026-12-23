using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.IO;

namespace RedStrata.Storage.Tests;

/// <summary>After the given number of writes and deletes every further one fails, as if the process had been killed.</summary>
internal sealed class StoppingFileSystem(IFileSystem inner) : IFileSystem
{
    private int _left = int.MaxValue;

    /// <summary>Free space to report. Null asks the inner file system.</summary>
    public long? Free { get; set; }

    /// <summary>Name of a file that another program holds, so that reading it fails.</summary>
    public string? Locked { get; set; }

    /// <summary>Name of a file that another program holds, so that it cannot be deleted.</summary>
    public string? Undeletable { get; set; }

    public bool Stopped { get; private set; }

    public void StopAfter(int count) => _left = count;

    private void Step()
    {
        if (_left-- > 0) return;
        _left = 0;
        Stopped = true;
        throw new IOException("stopped");
    }

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data)
    {
        Step();
        inner.WriteAllBytesAtomic(path, data);
    }

    public void Delete(string path)
    {
        Step();
        if (Path.GetFileName(path) == Undeletable) throw new IOException("held");
        inner.Delete(path);
    }

    public bool FileExists(string path) => inner.FileExists(path);
    public bool DirectoryExists(string path) => inner.DirectoryExists(path);
    public void CreateDirectory(string path) => inner.CreateDirectory(path);
    public Stream OpenRead(string path) => inner.OpenRead(path);
    public byte[] ReadAllBytes(string path) => Path.GetFileName(path) == Locked ? throw new IOException("locked") : inner.ReadAllBytes(path);
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) =>
        inner.EnumerateFiles(directory, pattern, recursive);
    public IEnumerable<string> EnumerateDirectories(string directory) => inner.EnumerateDirectories(directory);
    public long? AvailableBytes(string path) => Free ?? inner.AvailableBytes(path);
    public long GetLength(string path) => inner.GetLength(path);
    public DateTime GetLastWriteTimeUtc(string path) => inner.GetLastWriteTimeUtc(path);
    public IReadOnlyFileView Map(string path) => inner.Map(path);
}
