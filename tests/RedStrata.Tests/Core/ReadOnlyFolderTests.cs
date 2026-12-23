using System;
using System.IO;
using System.Linq;
using RedStrata.Core.IO;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class ReadOnlyFolderTests : IDisposable
{
    private readonly string _parent = Directory.CreateTempSubdirectory("rs-core-tests-").FullName;
    private readonly ReadOnlyFolder _files;

    public ReadOnlyFolderTests()
    {
        string root = Path.Combine(_parent, "root");
        Directory.CreateDirectory(Path.Combine(root, "content", "deep"));
        File.WriteAllText(Path.Combine(_parent, "secret.txt"), "no");
        File.WriteAllText(Path.Combine(root, "top.txt"), "top");
        File.WriteAllText(Path.Combine(root, "content", "a.rspak"), "pak");
        File.WriteAllText(Path.Combine(root, "content", "deep", "b.txt"), "b");
        _files = new ReadOnlyFolder(root);
    }

    public void Dispose() => Directory.Delete(_parent, recursive: true);

    [Test]
    public void ReadsFilesOfTheFolder()
    {
        Assert.True(_files.FileExists("top.txt") && _files.FileExists("content/a.rspak") && !_files.FileExists("content") && !_files.FileExists("a.rspak"));
        Assert.True(_files.DirectoryExists("") && _files.DirectoryExists("content/deep") && !_files.DirectoryExists("other"));
        Assert.SequenceEqual("pak"u8.ToArray(), _files.ReadAllBytes("content/a.rspak"));
        Assert.Equal(3L, _files.GetLength("top.txt"));
        Assert.Equal(DateTime.UtcNow.Year, _files.GetLastWriteTimeUtc("top.txt").AddMinutes(1).Year);
        using Stream stream = _files.OpenRead("top.txt");
        Assert.Equal((int)'t', stream.ReadByte());
        using IReadOnlyFileView view = _files.Map("content/a.rspak");
        Assert.SequenceEqual("ak"u8.ToArray(), view.Span(1, 2).ToArray());
        Assert.Throws<FileNotFoundException>(() => _files.ReadAllBytes("missing.txt"));
    }

    [Test]
    public void ListsPathsThatItCanRead()
    {
        Assert.Equal("top.txt", string.Join(' ', _files.EnumerateFiles("")));
        Assert.Equal("content/deep/b.txt top.txt", string.Join(' ', _files.EnumerateFiles("", "*.txt", recursive: true).Order(StringComparer.Ordinal)));
        Assert.Equal("content", string.Join(' ', _files.EnumerateDirectories("")));
        Assert.Equal("content/deep", string.Join(' ', _files.EnumerateDirectories("content")));
        Assert.Equal(0, _files.EnumerateFiles("missing").Count() + _files.EnumerateDirectories("missing").Count());
        Assert.Equal(0, new ReadOnlyFolder(Path.Combine(_parent, "missing")).EnumerateFiles("").Count());
    }

    [Test]
    public void PathsCannotLeaveTheFolder()
    {
        string absolute = Path.Combine(_parent, "secret.txt");
        foreach (string path in new[]
        {
            "..", "../secret.txt", "content/../../secret.txt", "content/..", ".", "./top.txt", "/top.txt", "//server/share", "\\top.txt", "..\\secret.txt",
            "content\\a.rspak", "C:top.txt", "C:/top.txt", "C:\\top.txt", "top.txt:stream", "content/", "content//a.rspak", ".. /secret.txt", "... /x", "top.txt.",
            "top.txt ", " ", "a\0b", absolute, absolute.Replace('\\', '/'),
        })
        {
            Assert.Throws<ArgumentException>(() => _files.FileExists(path));
            Assert.Throws<ArgumentException>(() => _files.DirectoryExists(path));
            Assert.Throws<ArgumentException>(() => _files.ReadAllBytes(path));
            Assert.Throws<ArgumentException>(() => _files.OpenRead(path));
            Assert.Throws<ArgumentException>(() => _files.Map(path));
            Assert.Throws<ArgumentException>(() => _files.GetLength(path));
            Assert.Throws<ArgumentException>(() => _files.GetLastWriteTimeUtc(path));
            Assert.Throws<ArgumentException>(() => _files.EnumerateFiles(path));
            Assert.Throws<ArgumentException>(() => _files.EnumerateDirectories(path));
        }

        foreach (string pattern in new[] { "../*", "..\\*", "..", "content/*", "C:*" })
        {
            Assert.Throws<ArgumentException>(() => _files.EnumerateFiles("", pattern));
        }
    }

    [Test]
    public void NothingCanBeWritten()
    {
        Assert.Throws<NotSupportedException>(() => _files.WriteAllBytesAtomic("top.txt", [1]));
        Assert.Throws<NotSupportedException>(() => _files.CreateDirectory("new"));
        Assert.Throws<NotSupportedException>(() => _files.Delete("top.txt"));
        Assert.Equal(3L, _files.GetLength("top.txt"));
    }
}
