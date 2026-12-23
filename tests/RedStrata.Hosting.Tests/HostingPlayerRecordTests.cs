using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Testing;

namespace RedStrata.Hosting.Tests;

/// <summary>A stored player record that cannot be used is reported and kept, never replaced in silence.</summary>
public static class HostingPlayerRecordTests
{
    private const ulong Player = 0xAB;
    private const ulong Other = 0xCD;
    private static readonly byte[] Old = [1, 2, 3, 4, 5, 6, 7, 8];
    private static readonly byte[] New = [9, 9, 9];

    private sealed class Lines : ILogSink
    {
        public List<string> All { get; } = [];
        public void Write(LogLevel level, string category, string message, Exception? error) => All.Add(message);
        public int Count(string text) => All.FindAll(line => line.Contains(text, StringComparison.Ordinal)).Count;
    }

    private static byte[] FlipByte(byte[] bytes)
    {
        bytes = (byte[])bytes.Clone();
        bytes[^1] ^= 0x01;
        return bytes;
    }

    /// <summary>With and without the game asking for the record first; the new record may equal the old one.</summary>
    [Test]
    public static void ADamagedRecordIsReportedAndMovedAside()
    {
        foreach (Func<byte[], byte[]> damage in new Func<byte[], byte[]>[] { FlipByte, b => b[..(b.Length / 2)], _ => [] })
        {
            foreach (bool ask in new[] { true, false })
            {
                foreach (byte[] next in new[] { New, Old })
                {
                    WithRecord((root, options, log) =>
                    {
                        string file = RecordFile(root);
                        byte[] damaged = damage(File.ReadAllBytes(file));
                        File.WriteAllBytes(file, damaged);
                        using (var world = new HostedWorld(options))
                        {
                            Assert.Equal(0, world.DamagedPlayers.Count);
                            for (int i = 0; ask && i < 3; i++)
                            {
                                Assert.Equal(PlayerRecordStatus.Damaged, world.ReadPlayerRecord(Player, out byte[]? none));
                                Assert.False(world.TryReadPlayerRecord(Player, out _));
                                Assert.Null(none);
                                Assert.True(world.DamagedPlayers.Contains(Player));
                            }

                            Assert.SequenceEqual(damaged, File.ReadAllBytes(file), "the file stays until the next write");
                            world.WritePlayerRecord(Player, next);
                            world.WritePlayerRecord(Player, next);
                            Assert.SequenceEqual(damaged, File.ReadAllBytes(Aside(root)));
                            Assert.True(world.TryReadPlayerRecord(Player, out byte[]? now));
                            Assert.SequenceEqual(next, now!);
                            Assert.True(world.DamagedPlayers.Contains(Player), "still reported in this session");
                            Assert.Equal(1, world.DamagedPlayers.Count);
                            Assert.Equal(1, log.Count("is damaged"));
                            Assert.True(world.TryReadPlayerRecord(Other, out _));
                        }

                        using var reopened = new HostedWorld(options);
                        Assert.True(reopened.TryReadPlayerRecord(Player, out byte[]? stored));
                        Assert.SequenceEqual(next, stored!);
                        Assert.Equal(0, reopened.DamagedPlayers.Count);
                        Assert.SequenceEqual(damaged, File.ReadAllBytes(Aside(root)));
                    });
                }
            }
        }
    }

    [Test]
    public static void ASecondDamagedFileDoesNotReplaceTheFirst()
    {
        WithRecord((root, options, _) =>
        {
            for (int round = 1; round <= 3; round++)
            {
                File.WriteAllBytes(RecordFile(root), [(byte)round]);
                using var world = new HostedWorld(options);
                world.WritePlayerRecord(Player, Old); // the same content, so the same file name
                Assert.Equal(round, Directory.GetFiles(Path.Combine(root, "damaged")).Length);
            }
        });
    }

    [Test]
    public static void AMissingFileIsDamageToo()
    {
        WithRecord((root, options, log) =>
        {
            File.Delete(RecordFile(root));
            using var world = new HostedWorld(options);
            Assert.Equal(PlayerRecordStatus.Damaged, world.ReadPlayerRecord(Player, out _));
            Assert.True(world.DamagedPlayers.Contains(Player));
            world.WritePlayerRecord(Player, New);
            Assert.True(world.TryReadPlayerRecord(Player, out _));
        });
    }

    /// <summary>The disk fails for a moment. The game starts the player afresh, but the good record survives.</summary>
    [Test]
    public static void ARecordThatCannotBeReadIsNotReplacedInSilence()
    {
        WithRecord((root, options, log) =>
        {
            byte[] good = File.ReadAllBytes(RecordFile(root));
            var files = new FlakyFileSystem(new PhysicalFileSystem(), "player_", failReads: 3);
            using var world = new HostedWorld(options with { FileSystem = files });
            Assert.Equal(PlayerRecordStatus.Unreadable, world.ReadPlayerRecord(Player, out byte[]? none));
            Assert.Null(none);
            Assert.Equal(PlayerRecordStatus.Unreadable, world.ReadPlayerRecord(Player, out _));
            Assert.Equal(1, log.Count("cannot be read right now"));
            Assert.Equal(0, world.DamagedPlayers.Count);
            Assert.Throws<IOException>(() => world.WritePlayerRecord(Player, New));
            Assert.SequenceEqual(good, File.ReadAllBytes(RecordFile(root)));

            world.WritePlayerRecord(Player, New);
            Assert.SequenceEqual(good, File.ReadAllBytes(Aside(root)));
            Assert.True(world.TryReadPlayerRecord(Player, out byte[]? now));
            Assert.SequenceEqual(New, now!);
        });
    }

    /// <summary>The record was fine before. The player leaves and comes back while the file is locked.</summary>
    [Test]
    public static void ARecordThatBecomesUnreadableIsKeptToo()
    {
        foreach (bool writeFirst in new[] { true, false })
        {
            WithRecord((root, options, _) =>
            {
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "player_");
                using var world = new HostedWorld(options with { FileSystem = files });
                if (writeFirst) world.WritePlayerRecord(Player, Old);
                else Assert.Equal(PlayerRecordStatus.Found, world.ReadPlayerRecord(Player, out byte[]? _));
                byte[] good = File.ReadAllBytes(RecordFile(root));

                files.FailReads(1);
                Assert.Equal(PlayerRecordStatus.Unreadable, world.ReadPlayerRecord(Player, out byte[]? _));
                files.FailReads(1);
                Assert.Throws<IOException>(() => world.WritePlayerRecord(Player, New));
                Assert.SequenceEqual(good, File.ReadAllBytes(RecordFile(root)));
                world.WritePlayerRecord(Player, New);
                Assert.SequenceEqual(good, File.ReadAllBytes(Aside(root)));

                // The game has seen what is stored, so a lock on the old file does not stop a write.
                files.FailReads(1);
                world.WritePlayerRecord(Player, Old);
                Assert.Equal(PlayerRecordStatus.Found, world.ReadPlayerRecord(Player, out byte[]? now));
                Assert.SequenceEqual(Old, now!);
            });
        }
    }

    /// <summary>No room for the copy: every write fails until there is.</summary>
    [Test]
    public static void ARecordIsNotReplacedWhileItsCopyFails()
    {
        foreach (bool damaged in new[] { true, false })
        {
            WithRecord((root, options, _) =>
            {
                if (damaged) File.WriteAllBytes(RecordFile(root), FlipByte(File.ReadAllBytes(RecordFile(root))));
                byte[] before = File.ReadAllBytes(RecordFile(root));
                var files = new FlakyFileSystem(new PhysicalFileSystem(), "player_", failReads: damaged ? 0 : 1);
                using var world = new HostedWorld(options with { FileSystem = files });
                world.ReadPlayerRecord(Player, out byte[]? _);
                files.FailWrites(3);
                for (int i = 0; i < 3; i++)
                {
                    Assert.Throws<IOException>(() => world.WritePlayerRecord(Player, New));
                    Assert.SequenceEqual(before, File.ReadAllBytes(RecordFile(root)));
                }

                world.WritePlayerRecord(Player, New);
                Assert.SequenceEqual(before, File.ReadAllBytes(Aside(root)));
                Assert.Equal(PlayerRecordStatus.Found, world.ReadPlayerRecord(Player, out byte[]? _));
            });
        }
    }

    /// <summary>The file is damaged after it was read. Storage would take it for the new record, which has the same name.</summary>
    [Test]
    public static void WritingTheSameContentRepairsADamagedFile()
    {
        WithRecord((root, options, _) =>
        {
            using (var world = new HostedWorld(options))
            {
                Assert.Equal(PlayerRecordStatus.Found, world.ReadPlayerRecord(Player, out byte[]? _));
                File.WriteAllBytes(RecordFile(root), FlipByte(File.ReadAllBytes(RecordFile(root))));
                world.WritePlayerRecord(Player, Old);
            }

            using var reopened = new HostedWorld(options);
            Assert.Equal(PlayerRecordStatus.Found, reopened.ReadPlayerRecord(Player, out byte[]? _));
        });
    }

    [Test]
    public static void IntactAndAbsentRecordsLeaveNothingAside()
    {
        WithRecord((root, options, log) =>
        {
            using var world = new HostedWorld(options);
            world.WritePlayerRecord(Player, New);
            Assert.Equal(PlayerRecordStatus.Missing, world.ReadPlayerRecord(77, out _));
            world.WritePlayerRecord(77, New);
            Assert.Equal(PlayerRecordStatus.Found, world.ReadPlayerRecord(77, out _));
            Assert.Equal(0, world.DamagedPlayers.Count);
            Assert.Equal(0, log.All.Count);
            Assert.False(Directory.Exists(Path.Combine(root, "damaged")));
        });
    }

    private static string RecordFile(string root) => Single(Path.Combine(root, "globals"));

    private static string Aside(string root) => Single(Path.Combine(root, "damaged"));

    private static string Single(string folder)
    {
        string[] files = Directory.GetFiles(folder, "player_" + Player.ToString("x16") + ".*");
        Assert.Equal(1, files.Length);
        return files[0];
    }

    /// <summary>Runs <paramref name="body"/> on a world that already holds a record for both players.</summary>
    private static void WithRecord(Action<string, HostedWorldOptions, Lines> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-players-" + Guid.NewGuid().ToString("N"));
        var log = new Lines();
        HostedWorldOptions options = HostingPersistenceTests.OptionsForRoot(root) with { Logger = new Logger(log, "test") };
        try
        {
            using (var world = new HostedWorld(options))
            {
                world.WritePlayerRecord(Player, Old);
                world.WritePlayerRecord(Other, Old);
            }

            body(root, options, log);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
