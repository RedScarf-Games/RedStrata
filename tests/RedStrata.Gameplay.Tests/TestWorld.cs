using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Determinism;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.World;

namespace RedStrata.Gameplay.Tests;

/// <summary>The blocks of HelloVoxel, in the same order.</summary>
internal sealed class HelloBlocks
{
    public BlockSet Set { get; } = new();
    public MaterialId Grass { get; }
    public MaterialId Dirt { get; }
    public MaterialId Stone { get; }
    public MaterialId Brick { get; }

    public HelloBlocks()
    {
        Grass = Set.Add("hello:grass", 0x5CA840);
        Dirt = Set.Add("hello:dirt", 0x855E3D);
        Stone = Set.Add("hello:stone", 0x8C8C91);
        Brick = Set.Add("hello:brick", 0xB84D38);
    }
}

/// <summary>The HelloVoxel hills written against <see cref="HeightGenerator"/>.</summary>
internal sealed class Hills(HelloBlocks blocks) : HeightGenerator("hello:hills", 1)
{
    protected override int HeightAt(ulong seed, int x, int z) =>
        16 + (int)(Noise.Fbm2(seed, x / 48.0, z / 48.0, octaves: 3) * 14);

    protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) =>
        depth == 0 ? blocks.Grass : depth < 4 ? blocks.Dirt : blocks.Stone;
}

/// <summary>Flat ground whose first empty cell is <see cref="Top"/>, with optional steps per column.</summary>
internal sealed class Flat(HelloBlocks blocks, Func<int, int, int>? height = null) : HeightGenerator("test:flat", 1)
{
    public const int Top = 10;

    protected override int HeightAt(ulong seed, int x, int z) => height?.Invoke(x, z) ?? Top;

    protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => blocks.Stone;
}

/// <summary>A temporary save directory with everything needed to open a world in it, more than once.</summary>
internal sealed class TestWorld : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "rs-gameplay-" + Guid.NewGuid().ToString("N"));
    public ListSink Log { get; } = new();
    public HelloBlocks Blocks { get; private set; } = new();
    public IFileSystem? Files { get; init; }
    public Func<int, int, int>? Height { get; init; }
    public int StepsPerSecond { get; init; } = 60;

    public GameWorldOptions Options()
    {
        Blocks = new HelloBlocks();
        return new GameWorldOptions(Root, 1, Blocks.Set.Registry, new Flat(Blocks, Height))
        {
            Layout = new WorldLayout(-32, 64),
            ViewRadius = 2,
            StepsPerSecond = StepsPerSecond,
            FileSystem = Files,
            Logger = new Logger(Log, "test"),
        };
    }

    public GameWorld Open() => GameWorld.Open(Options());

    /// <summary>The newest file of a region. The one of the save before may be there too.</summary>
    public string RegionFile(int rx, int rz)
    {
        string[] found = Directory.GetFiles(Path.Combine(Root, "regions"), "r." + rx + "." + rz + ".*");
        if (found.Length == 0) throw new InvalidOperationException("No region file.");
        Array.Sort(found, static (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
        return found[0];
    }

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}

/// <summary>Keeps log lines.</summary>
internal sealed class ListSink : ILogSink
{
    public List<string> Lines { get; } = [];

    public void Write(LogLevel level, string category, string message, Exception? error) => Lines.Add(level + ": " + message);

    public int Count(string text)
    {
        int n = 0;
        foreach (string line in Lines)
        {
            if (line.Contains(text, StringComparison.Ordinal)) n++;
        }

        return n;
    }
}

/// <summary>A physical file system whose reads of one path part, or all writes, can be made to fail.</summary>
internal sealed class FaultyFileSystem : IFileSystem
{
    private readonly PhysicalFileSystem _inner = new();

    /// <summary>Thrown by every write while set.</summary>
    public Exception? WriteError { get; set; }

    /// <summary>Reads of paths that contain this text fail while set.</summary>
    public string? UnreadablePart { get; set; }

    public bool FileExists(string path) => _inner.FileExists(path);
    public bool DirectoryExists(string path) => _inner.DirectoryExists(path);
    public void CreateDirectory(string path) => _inner.CreateDirectory(path);
    public Stream OpenRead(string path) { CheckRead(path); return _inner.OpenRead(path); }
    public byte[] ReadAllBytes(string path) { CheckRead(path); return _inner.ReadAllBytes(path); }
    public IReadOnlyFileView Map(string path) { CheckRead(path); return _inner.Map(path); }
    public void Delete(string path) => _inner.Delete(path);
    public long GetLength(string path) => _inner.GetLength(path);
    public DateTime GetLastWriteTimeUtc(string path) => _inner.GetLastWriteTimeUtc(path);
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) =>
        _inner.EnumerateFiles(directory, pattern, recursive);

    public IEnumerable<string> EnumerateDirectories(string directory) => _inner.EnumerateDirectories(directory);

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data)
    {
        if (WriteError is not null) throw WriteError;
        _inner.WriteAllBytesAtomic(path, data);
    }

    private void CheckRead(string path)
    {
        if (UnreadablePart is not null && path.Contains(UnreadablePart, StringComparison.Ordinal))
        {
            throw new IOException("test: cannot read now");
        }
    }
}
