using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class SmallFileAndLogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rs-core-tests-").FullName;
    private readonly PhysicalFileSystem _fs = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Only OpenRead works; the reported length is wrong on purpose.</summary>
    private sealed class StreamOnly(Func<Stream> open) : IFileSystem
    {
        public Stream OpenRead(string path) => open();
        public long GetLength(string path) => 0;
        public bool FileExists(string path) => true;
        public bool DirectoryExists(string path) => false;
        public void CreateDirectory(string path) => throw new NotSupportedException();
        public byte[] ReadAllBytes(string path) => throw new NotSupportedException();
        public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data) => throw new NotSupportedException();
        public void Delete(string path) => throw new NotSupportedException();
        public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) => [];
        public DateTime GetLastWriteTimeUtc(string path) => DateTime.UnixEpoch;
        public IReadOnlyFileView Map(string path) => throw new NotSupportedException();
    }

    /// <summary>Gives at most three bytes per read, up to <paramref name="total"/>.</summary>
    private sealed class Trickle(long total) : Stream
    {
        public long Given { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Given; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(Math.Min(count, 3), total - Given);
            for (int i = 0; i < n; i++) buffer[offset + i] = (byte)(Given + i);
            Given += n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Test]
    public void DirectoriesAreListed()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a", "deeper"));
        Directory.CreateDirectory(Path.Combine(_root, "b"));
        File.WriteAllText(Path.Combine(_root, "file"), "");
        IFileSystem files = _fs;
        Assert.SequenceEqual(
            new[] { Path.Combine(_root, "a"), Path.Combine(_root, "b") },
            files.EnumerateDirectories(_root).Order(StringComparer.Ordinal));
        Assert.False(files.EnumerateDirectories(Path.Combine(_root, "missing")).Any());
    }

    [Test]
    public void DirectoryListingIsOptional()
    {
        IFileSystem files = new StreamOnly(() => Stream.Null);
        Assert.Throws<NotSupportedException>(() => files.EnumerateDirectories("x"));
    }

    [Test]
    public void SmallFilesAreReadUpToTheLimit()
    {
        string path = Path.Combine(_root, "f");
        byte[] data = new byte[10000];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 7);
        File.WriteAllBytes(path, data);
        Assert.True(_fs.TryReadSmall(path, data.Length, out byte[] read));
        Assert.SequenceEqual(data, read);
        Assert.True(_fs.TryReadSmall(path, int.MaxValue, out read));
        Assert.Equal(data.Length, read.Length);
        Assert.False(_fs.TryReadSmall(path, data.Length - 1, out read));
        Assert.Equal(0, read.Length);
        Assert.False(_fs.TryReadSmall(path, 0, out _));
        File.WriteAllBytes(path, []);
        Assert.True(_fs.TryReadSmall(path, 0, out read));
        Assert.Equal(0, read.Length);
    }

    [Test]
    public void UnreadableSmallFilesAreRefused()
    {
        Assert.False(_fs.TryReadSmall(Path.Combine(_root, "missing"), 10, out byte[] read));
        Assert.Equal(0, read.Length);
        Assert.False(_fs.TryReadSmall(Path.Combine(_root, "no", "folder"), 10, out _));
        Assert.False(_fs.TryReadSmall(_root, 10, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => _fs.TryReadSmall("f", -1, out _));
    }

    [Test]
    public void TheLimitHoldsWhileReading()
    {
        var endless = new Trickle(long.MaxValue);
        Assert.False(new StreamOnly(() => endless).TryReadSmall("f", 5000, out _));
        Assert.Equal(5001L, endless.Given);

        Assert.True(new StreamOnly(() => new Trickle(5000)).TryReadSmall("f", 5000, out byte[] read));
        Assert.Equal(5000, read.Length);
        Assert.Equal(unchecked((byte)4999), read[4999]);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Test]
    public void LogKeepsWarningsAndErrors()
    {
        string path = Path.Combine(_root, "logs", "game.log");
        var sink = new FileLogSink(path);
        sink.Write(LogLevel.Info, "net", "quiet", null);
        Assert.False(File.Exists(path));
        sink.Write(LogLevel.Warning, "net", "Привет", null);
        sink.Write(LogLevel.Error, "world", "broke", new InvalidOperationException("inner"));
        string text = File.ReadAllText(path);
        Assert.True(text.Contains("Warning [net] Привет"));
        Assert.True(text.Contains("Error [world] broke"));
        Assert.True(text.Contains("InvalidOperationException: inner"));
        Assert.False(text.Contains("quiet"));
    }

    [Test]
    public void LogRenamesAFullFile()
    {
        string path = Path.Combine(_root, "game.log");
        var sink = new FileLogSink(path, LogLevel.Info, maxBytes: 200);
        for (int i = 0; i < 30; i++)
        {
            sink.Write(LogLevel.Info, "c", "line " + i, null);
            Assert.True(new FileInfo(path).Length <= 200);
        }
        Assert.True(new FileInfo(path + ".old").Length <= 200);
        Assert.True(File.ReadAllText(path).Contains("line 29"));
        Assert.Equal(2, Directory.GetFiles(_root).Length);
    }

    [Test]
    public void LogCutsALineLongerThanTheLimit()
    {
        string path = Path.Combine(_root, "game.log");
        var sink = new FileLogSink(path, maxBytes: 101);
        sink.Write(LogLevel.Error, "c", new string('ж', 100_000), null);
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length is > 90 and <= 101);
        Assert.Equal((byte)'\n', bytes[^1]);
        new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
    }

    private sealed class BrokenError : Exception
    {
        public override string ToString() => throw new InvalidOperationException();
    }

    [Test]
    public void LogNeverThrows()
    {
        new FileLogSink("").Write(LogLevel.Error, "c", "m", null);
        new FileLogSink(null!).Write(LogLevel.Error, "c", "m", null);
        new FileLogSink("bad\0path").Write(LogLevel.Error, "c", "m", null);
        new FileLogSink(_root).Write(LogLevel.Error, "c", "m", null);
        new FileLogSink(Path.Combine(_root, "zero"), maxBytes: 0).Write(LogLevel.Error, "c", "m", null);
        new FileLogSink(Path.Combine(_root, "e.log")).Write(LogLevel.Error, "c", "m", new BrokenError());
        Assert.False(File.Exists(Path.Combine(_root, "zero")));
    }

    [Test]
    public void LogStaysBoundedWhenTheRenameFails()
    {
        string path = Path.Combine(_root, "game.log");
        Directory.CreateDirectory(path + ".old");
        var sink = new FileLogSink(path, maxBytes: 100);
        for (int i = 0; i < 20; i++) sink.Write(LogLevel.Error, "c", "line " + i, null);
        Assert.True(new FileInfo(path).Length <= 100);
    }

    [Test]
    public void LogAcceptsManyThreads()
    {
        string path = Path.Combine(_root, "game.log");
        var sink = new FileLogSink(path);
        Parallel.For(0, 200, i => sink.Write(LogLevel.Error, "c", "entry", null));
        Assert.Equal(200, Count(File.ReadAllText(path), "[c] entry\n"));
    }
}
