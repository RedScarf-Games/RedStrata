using System;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class PhysicalFileSystemTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rs-core-tests-").FullName;
    private readonly PhysicalFileSystem _fs = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Test]
    public void AtomicWriteCreatesFoldersAndReplaces()
    {
        string path = Path.Combine(_root, "a", "b.bin");
        _fs.WriteAllBytesAtomic(path, [1, 2, 3]);
        _fs.WriteAllBytesAtomic(path, [4]);
        Assert.SequenceEqual(new byte[] { 4 }, File.ReadAllBytes(path));
        Assert.Equal(1, Directory.GetFileSystemEntries(Path.Combine(_root, "a")).Length);
    }

    [Test]
    public void TemporaryNamesCannotBePrepared()
    {
        // A downloaded folder could hold a link under a name that can be guessed.
        string path = Path.Combine(_root, "a.bin");
        string guessed = path + ".tmp-" + Environment.ProcessId + "-" + Environment.CurrentManagedThreadId;
        File.WriteAllText(guessed, "theirs");
        _fs.WriteAllBytesAtomic(path, [1]);
        Assert.Equal("theirs", File.ReadAllText(guessed));
    }

    [Test]
    public void FailedWritesLeaveNoTemporaryFile()
    {
        string path = Path.Combine(_root, "folder");
        Directory.CreateDirectory(path);
        try
        {
            _fs.WriteAllBytesAtomic(path, [1]);
            Assert.Fail("a folder cannot be replaced by a file");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        Assert.SequenceEqual(new[] { path }, Directory.GetFileSystemEntries(_root));
    }
}
