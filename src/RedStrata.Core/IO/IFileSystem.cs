using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace RedStrata.Core.IO;

/// <summary>
/// File access used by the engine. Platforms with special storage (console save data, Android assets) supply their own
/// implementation; engine code never calls <see cref="File"/> directly.
/// </summary>
public interface IFileSystem
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    Stream OpenRead(string path);
    byte[] ReadAllBytes(string path);

    /// <summary>Writes through a temporary file, flushes it to the device and atomically replaces <paramref name="path"/>.</summary>
    void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data);

    void Delete(string path);
    IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false);

    /// <summary>
    /// Direct subdirectories of <paramref name="directory"/>, each as a path that starts with it; empty when it does not
    /// exist. File systems that cannot list directories keep this default, which throws <see cref="NotSupportedException"/>.
    /// </summary>
    IEnumerable<string> EnumerateDirectories(string directory) => throw new NotSupportedException();

    /// <summary>Free space for the user on the volume of <paramref name="path"/>, or null when it is not known.</summary>
    long? AvailableBytes(string path) => null;

    long GetLength(string path);
    DateTime GetLastWriteTimeUtc(string path);

    /// <summary>Read-only view of a whole file, memory-mapped where the platform supports it.</summary>
    IReadOnlyFileView Map(string path);
}

/// <summary>Read-only bytes of a file. Dispose to release the mapping.</summary>
public interface IReadOnlyFileView : IDisposable
{
    long Length { get; }

    /// <summary>A span over part of the file. Valid until the view is disposed.</summary>
    ReadOnlySpan<byte> Span(long offset, int length);
}

/// <summary>Host operating system file system (Windows, Linux, Android app storage).</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public Stream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);
    public long GetLength(string path) => new FileInfo(path).Length;
    public DateTime GetLastWriteTimeUtc(string path) => File.GetLastWriteTimeUtc(path);

    public void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            : [];

    public long? AvailableBytes(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // a network path, for example
        }
    }

    public IEnumerable<string> EnumerateDirectories(string directory) =>
        Directory.Exists(directory) ? Directory.EnumerateDirectories(directory) : [];

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        // Random and new, so that nobody can put a link there first and have the data written to its target.
        string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
            {
                fs.Write(data);
                fs.Flush(flushToDisk: true);
            }
            Replace(temp, path);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void Replace(string temp, string path)
    {
        // Windows can briefly refuse the rename while a virus scanner or indexer holds the target.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 6)
            {
                Thread.Sleep(10 << attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < 6)
            {
                Thread.Sleep(10 << attempt);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The error that led here matters more.
        }
    }

    public IReadOnlyFileView Map(string path)
    {
        long length = GetLength(path);
        if (length == 0) return new ArrayFileView([]);
        return new MappedFileView(path, length);
    }

    private sealed unsafe class MappedFileView : IReadOnlyFileView
    {
        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewAccessor _view;
        private byte* _pointer;

        public MappedFileView(string path, long length)
        {
            Length = length;
            _file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            _view = _file.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _pointer);
            _pointer += _view.PointerOffset;
        }

        public long Length { get; }

        public ReadOnlySpan<byte> Span(long offset, int length)
        {
            if (_pointer == null) throw new ObjectDisposedException(nameof(MappedFileView));
            if (offset < 0 || length < 0 || offset + length > Length) throw new ArgumentOutOfRangeException(nameof(offset));
            return new ReadOnlySpan<byte>(_pointer + offset, length);
        }

        public void Dispose()
        {
            if (_pointer == null) return;
            _pointer = null;
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
        }
    }
}

/// <summary>File view over an in-memory array (platforms without memory mapping, tests).</summary>
public sealed class ArrayFileView(byte[] data) : IReadOnlyFileView
{
    public long Length => data.Length;

    public ReadOnlySpan<byte> Span(long offset, int length) => data.AsSpan(checked((int)offset), length);

    public void Dispose() { }
}
