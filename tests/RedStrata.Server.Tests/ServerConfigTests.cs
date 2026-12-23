using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RedStrata.Core.IO;
using RedStrata.Server.Config;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>In-memory <see cref="IFileSystem"/> double shared by the server config and identity tests.</summary>
internal sealed class MemFileSystem : IFileSystem
{
    public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);

    public bool FileExists(string path) => Files.ContainsKey(path);
    public bool DirectoryExists(string path) => false;
    public void CreateDirectory(string path) { }
    public Stream OpenRead(string path) => new MemoryStream(ReadAllBytes(path), writable: false);
    public byte[] ReadAllBytes(string path) => Files.TryGetValue(path, out var b) ? (byte[])b.Clone() : throw new FileNotFoundException(path);
    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data) => Files[path] = data.ToArray();
    public void Delete(string path) => Files.Remove(path);
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false) => Files.Keys;
    public long GetLength(string path) => ReadAllBytes(path).LongLength;
    public DateTime GetLastWriteTimeUtc(string path) => DateTime.UtcNow;
    public IReadOnlyFileView Map(string path) => new ArrayFileView(ReadAllBytes(path));
}

/// <summary>Tests for <see cref="ServerConfigLoader"/>.</summary>
public sealed class ServerConfigTests
{
    private const string Path = "$cfg/server.json";

    private static ServerConfig? Parse(string json, List<ConfigDiagnostic> diags) =>
        ServerConfigLoader.Parse(Encoding.UTF8.GetBytes(json), diags);

    private static ServerConfig? LoadText(string json, List<ConfigDiagnostic> diags)
    {
        var fs = new MemFileSystem();
        fs.Files[Path] = Encoding.UTF8.GetBytes(json);
        return ServerConfigLoader.Load(fs, Path, diags);
    }

    private static bool HasError(List<ConfigDiagnostic> diags, string path) =>
        diags.Exists(d => d.Severity == ConfigSeverity.Error && d.Path == path);

    [Test]
    public void DefaultsWhenEmptyObject()
    {
        var diags = new List<ConfigDiagnostic>();
        var cfg = Parse("{}", diags);
        Assert.NotNull(cfg);
        Assert.Equal(0, diags.Count);
        Assert.Equal(27500, cfg!.Port);
        Assert.Equal(16, cfg.MaxPlayers);
        Assert.Equal(20, cfg.TickRate);
        Assert.Equal(8, cfg.ViewRadiusChunks);
        Assert.Equal("redstrata:hills", cfg.Generator);
        Assert.Equal(7420, cfg.Mcp.HttpPort);
        Assert.False(cfg.Mcp.Enabled);
        Assert.True(cfg.Mcp.LoopbackOnly);
    }

    [Test]
    public void DefaultTextLoadsWithoutDiagnostics()
    {
        var diags = new List<ConfigDiagnostic>();
        var fs = new MemFileSystem();
        fs.Files[Path] = ServerConfigLoader.DefaultText();
        var cfg = ServerConfigLoader.Load(fs, Path, diags);
        Assert.NotNull(cfg);
        Assert.Equal(0, diags.Count);
    }

    [Test]
    public void AcceptsCommentsAndTrailingCommas()
    {
        var diags = new List<ConfigDiagnostic>();
        var json = "{\n  // a comment\n  \"name\": \"Test\",\n  \"port\": 27600,\n}";
        var cfg = Parse(json, diags);
        Assert.NotNull(cfg);
        Assert.Equal(0, diags.Count);
        Assert.Equal("Test", cfg!.Name);
        Assert.Equal(27600, cfg.Port);
    }

    [Test]
    public void StringSeedIsHashedAndNumericSeedKept()
    {
        var diags = new List<ConfigDiagnostic>();
        var a = Parse("{\"seed\": \"hello\"}", diags);
        var b = Parse("{\"seed\": 42}", diags);
        Assert.Equal(0, diags.Count);
        Assert.Equal(RedStrata.Core.Determinism.Hash64.Of("hello"), a!.Seed);
        Assert.Equal(42UL, b!.Seed);
    }

    [Test]
    public void InvalidValuesReportErrorsAtCorrectPath()
    {
        var cases = new (string Json, string Path)[]
        {
            ("{\"port\": 0}", "$.port"),
            ("{\"port\": 70000}", "$.port"),
            ("{\"maxPlayers\": 0}", "$.maxPlayers"),
            ("{\"maxPlayers\": 2000}", "$.maxPlayers"),
            ("{\"tickRate\": 121}", "$.tickRate"),
            ("{\"viewRadiusChunks\": 1}", "$.viewRadiusChunks"),
            ("{\"name\": \"\"}", "$.name"),
            ("{\"name\": 5}", "$.name"),
            ("{\"lanDiscovery\": {\"port\": -1}}", "$.lanDiscovery.port"),
            ("{\"mcp\": {\"enabled\": \"yes\"}}", "$.mcp.enabled"),
            ("{\"contentPacks\": [1]}", "$.contentPacks[0]"),
        };
        foreach (var (json, path) in cases)
        {
            var diags = new List<ConfigDiagnostic>();
            var cfg = Parse(json, diags);
            Assert.Null(cfg, json);
            Assert.True(HasError(diags, path), json + " expected error at " + path);
        }
    }

    [Test]
    public void UnknownKeyIsWarningNotError()
    {
        var diags = new List<ConfigDiagnostic>();
        var cfg = Parse("{\"bogusKey\": 1}", diags);
        Assert.NotNull(cfg);
        Assert.True(diags.Exists(d => d.Severity == ConfigSeverity.Warning && d.Path.Contains("bogusKey")));
        Assert.False(diags.Exists(d => d.Severity == ConfigSeverity.Error));
    }

    [Test]
    public void RemoteMcpWithoutAllowRemoteIsError()
    {
        var diags = new List<ConfigDiagnostic>();
        var cfg = Parse("{\"mcp\": {\"loopbackOnly\": false}}", diags);
        Assert.Null(cfg);
        Assert.True(HasError(diags, "$.mcp.loopbackOnly"));
    }

    [Test]
    public void RemoteMcpWithAllowRemoteWarns()
    {
        var diags = new List<ConfigDiagnostic>();
        var cfg = Parse("{\"mcp\": {\"loopbackOnly\": false, \"allowRemote\": true}}", diags);
        Assert.NotNull(cfg);
        Assert.False(diags.Exists(d => d.Severity == ConfigSeverity.Error));
        Assert.True(diags.Exists(d => d.Severity == ConfigSeverity.Warning));
    }

    [Test]
    public void OversizeFileIsRejected()
    {
        var diags = new List<ConfigDiagnostic>();
        var fs = new MemFileSystem();
        fs.Files[Path] = new byte[ServerConfigLoader.MaxFileBytes + 1];
        var cfg = ServerConfigLoader.Load(fs, Path, diags);
        Assert.Null(cfg);
        Assert.True(diags.Exists(d => d.Severity == ConfigSeverity.Error));
    }

    [Test]
    public void LoadOrThrowThrowsOnError()
    {
        var fs = new MemFileSystem();
        fs.Files[Path] = Encoding.UTF8.GetBytes("{\"port\": -5}");
        Assert.Throws<ConfigException>(() => ServerConfigLoader.LoadOrThrow(fs, Path, new List<ConfigDiagnostic>()));
    }

    [Test]
    public void MissingFileIsError()
    {
        var diags = new List<ConfigDiagnostic>();
        var cfg = ServerConfigLoader.Load(new MemFileSystem(), Path, diags);
        Assert.Null(cfg);
        Assert.True(diags.Exists(d => d.Severity == ConfigSeverity.Error));
    }
}
