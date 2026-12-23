using System.Collections.Generic;
using System;
using System.Text.Json;
using RedStrata.Content.Packs;
using RedStrata.Content.Tests.Support;
using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Decodes a JSON object's "value" string; used to exercise the loader.</summary>
internal sealed class TextDecoder : IContentDecoder<string>
{
    public string Kind => "items";

    public string? Decode(ResourceKey key, JsonElement json, ContentDiagnostics diag)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("value", out JsonElement v)
            || v.ValueKind != JsonValueKind.String)
        {
            diag.Error("value", "expected string value");
            return null;
        }
        return v.GetString();
    }
}

/// <summary>Tests for the data loader: layering, inheritance and parse errors.</summary>
public sealed class LoaderTests
{
    private static PackSet Packs(InMemoryFileSystem fs, params string[] roots)
    {
        var sources = new List<IPackSource>();
        foreach (string root in roots)
        {
            fs.Put(root + "/pack.json", "{\"id\":\"" + root.Replace('/', '_') + "\",\"priority\":0}");
            sources.Add(new DirectoryPackSource(fs, root));
        }
        return PackSet.Resolve(sources, new ContentDiagnostics());
    }

    [Test]
    public void LaterPackOverridesEarlier()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("a/data/items/mod/sword.json", "{\"value\":\"base\"}");
        fs.Put("b/data/items/mod/sword.json", "{\"value\":\"patched\"}");
        var diag = new ContentDiagnostics();
        var result = ContentLoader.Load(Packs(fs, "a", "b"), new TextDecoder(), null, diag);
        Assert.False(diag.HasErrors);
        Assert.Equal("patched", result[ResourceKey.Parse("mod:sword")]);
    }

    [Test]
    public void ParentIsDeepMerged()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("a/data/items/mod/base.json", "{\"value\":\"base\"}");
        fs.Put("a/data/items/mod/child.json", "{\"parent\":\"mod:base\",\"value\":\"child\"}");
        var diag = new ContentDiagnostics();
        var result = ContentLoader.Load(Packs(fs, "a"), new TextDecoder(), null, diag);
        Assert.False(diag.HasErrors);
        Assert.Equal("child", result[ResourceKey.Parse("mod:child")]);
    }

    [Test]
    public void InheritanceCycleIsReported()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("a/data/items/mod/x.json", "{\"parent\":\"mod:y\",\"value\":\"x\"}");
        fs.Put("a/data/items/mod/y.json", "{\"parent\":\"mod:x\",\"value\":\"y\"}");
        var diag = new ContentDiagnostics();
        ContentLoader.Load(Packs(fs, "a"), new TextDecoder(), null, diag);
        Assert.True(diag.HasErrors);
    }

    [Test]
    public void MalformedJsonIsReportedNotThrown()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("a/data/items/mod/bad.json", "{\"value\": ");
        var diag = new ContentDiagnostics();
        var result = ContentLoader.Load(Packs(fs, "a"), new TextDecoder(), null, diag);
        Assert.True(diag.HasErrors);
        Assert.Equal(0, result.Count);
    }

    [Test]
    public void CommentsAndTrailingCommasAreAccepted()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("a/data/items/mod/ok.json", "// note\n{\"value\":\"fine\",}");
        var diag = new ContentDiagnostics();
        var result = ContentLoader.Load(Packs(fs, "a"), new TextDecoder(), null, diag);
        Assert.False(diag.HasErrors);
        Assert.Equal("fine", result[ResourceKey.Parse("mod:ok")]);
    }

    [Test]
    public void DecoderErrorsAreReported()
    {
        var fs = new InMemoryFileSystem();
        fs.Put("a/data/items/mod/wrong.json", "{\"value\":42}");
        var diag = new ContentDiagnostics();
        var result = ContentLoader.Load(Packs(fs, "a"), new TextDecoder(), null, diag);
        Assert.True(diag.HasErrors);
        Assert.False(result.ContainsKey(ResourceKey.Parse("mod:wrong")));
    }
}
