using RedStrata.Content.Packs;
using RedStrata.Content.Tests.Support;
using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Tests for pack manifests and dependency resolution.</summary>
public sealed class PackSetTests
{
    private static IPackSource Pack(InMemoryFileSystem fs, string root, string id, int priority, string deps = "")
    {
        fs.Put(root + "/pack.json",
            "{\"id\":\"" + id + "\",\"version\":\"1\",\"priority\":" + priority + ",\"dependsOn\":[" + deps + "]}");
        return new DirectoryPackSource(fs, root);
    }

    [Test]
    public void OrdersByPriorityThenId()
    {
        var fs = new InMemoryFileSystem();
        var diag = new ContentDiagnostics();
        PackSet set = PackSet.Resolve(
        [
            Pack(fs, "p/b", "bravo", 10),
            Pack(fs, "p/a", "alpha", 10),
            Pack(fs, "p/c", "core", 0),
        ], diag);
        Assert.False(diag.HasErrors);
        Assert.Equal(3, set.Packs.Count);
        Assert.Equal("core", set.Packs[0].Id);
        Assert.Equal("alpha", set.Packs[1].Id);
        Assert.Equal("bravo", set.Packs[2].Id);
    }

    [Test]
    public void DuplicateIdKeepsFirst()
    {
        var fs = new InMemoryFileSystem();
        var diag = new ContentDiagnostics();
        PackSet set = PackSet.Resolve(
        [
            Pack(fs, "p/one", "dup", 1),
            Pack(fs, "p/two", "dup", 2),
        ], diag);
        Assert.Equal(1, set.Packs.Count);
        Assert.Equal(1, set.Packs[0].Priority);
    }

    [Test]
    public void MissingDependencyIsRemoved()
    {
        var fs = new InMemoryFileSystem();
        var diag = new ContentDiagnostics();
        PackSet set = PackSet.Resolve([Pack(fs, "p/a", "alpha", 0, "\"ghost\"")], diag);
        Assert.Equal(0, set.Packs.Count);
        Assert.True(diag.HasErrors);
    }

    [Test]
    public void DependencyCycleIsDetected()
    {
        var fs = new InMemoryFileSystem();
        var diag = new ContentDiagnostics();
        PackSet set = PackSet.Resolve(
        [
            Pack(fs, "p/a", "alpha", 0, "\"beta\""),
            Pack(fs, "p/b", "beta", 0, "\"alpha\""),
        ], diag);
        Assert.True(diag.HasErrors);
        Assert.Equal(0, set.Packs.Count);
    }

    [Test]
    public void MissingManifestIsReported()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("p/x/readme.txt", "no manifest");
        var diag = new ContentDiagnostics();
        Assert.Null(ContentPack.Read(new DirectoryPackSource(fs, "p/x"), diag));
        Assert.True(diag.HasErrors);
    }

    [Test]
    public void InvalidPackIdIsRejected()
    {
        Assert.False(ContentPack.IsValidId(""));
        Assert.False(ContentPack.IsValidId("Has Space"));
        Assert.True(ContentPack.IsValidId("my-pack_1"));
    }
}
