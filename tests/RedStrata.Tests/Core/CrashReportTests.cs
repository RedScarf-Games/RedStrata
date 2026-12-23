using System;
using System.IO;
using System.Linq;
using System.Text;
using RedStrata.Core.Diagnostics;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class CrashReportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rs-core-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Test]
    public void KeepsTheNewestFive()
    {
        string folder = Path.Combine(_root, "logs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "crash-notes.txt"), "mine");
        var written = Enumerable.Range(0, 8).Select(i => CrashReport.Write(folder, "Game", "1.2", "PC", new IOException($"error {i}"), ["line"])).ToArray();
        Assert.Equal(8, written.Distinct().Count());
        Assert.SequenceEqual(written[3..], Directory.GetFiles(folder, "crash-2*.txt").Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(folder, "crash-notes.txt")));
        string text = File.ReadAllText(written[7]!);
        Assert.True(text.StartsWith("Game 1.2\n", StringComparison.Ordinal) && text.Contains("error 7") && text.EndsWith("Last log lines:\nline\n", StringComparison.Ordinal), text);
    }

    [Test]
    public void IsBounded()
    {
        string[] lines = Enumerable.Range(0, 3000).Select(i => $"{i} " + new string('\u20ac', 40)).ToArray();
        string path = CrashReport.Write(_root, new string('a', 5000), "", "", new IOException(new string('\u20ac', 100_000)), lines)!;
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length <= CrashReport.MaxBytes, $"{bytes.Length}");
        Assert.False(new UTF8Encoding(false, false).GetString(bytes).Contains('\ufffd'));

        // A normal error leaves room for the newest lines.
        string text = File.ReadAllText(CrashReport.Write(_root, "Game", "", "", new IOException("x"), lines)!);
        Assert.True(text.Contains("\n2999 ") && !text.Contains("\n0 ") && text.Length > 10_000);
        Assert.True(CrashReport.Write(_root, null!, null!, null!, new IOException("x"), [null!, "a"]) is not null);
    }

    [Test]
    public void DoesNotNameTheUser()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string text = File.ReadAllText(CrashReport.Write(_root, "Game", "", "", new IOException($"No access to {home}{Path.DirectorySeparatorChar}x"), [home + "/world"])!);
        Assert.True(!text.Contains(home) && text.Contains($"No access to ~{Path.DirectorySeparatorChar}x") && text.Contains("~/world"), text);
    }

    [Test]
    public void AnUnusableFolderGivesNull()
    {
        string file = Path.Combine(_root, "file");
        File.WriteAllText(file, "");
        Assert.Null(CrashReport.Write(file, "Game", "", "", new IOException("x"), []));
        Assert.Null(CrashReport.Write("", "Game", "", "", new IOException("x"), []));
        Assert.Null(CrashReport.Write("a\0b", "Game", "", "", new IOException("x"), []));
    }
}
