using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Tests for <see cref="ResourceKey"/> parsing and ordering.</summary>
public sealed class ResourceKeyTests
{
    [Test]
    public void ParseSplitsNamespaceAndPath()
    {
        ResourceKey key = ResourceKey.Parse("mygame:stone/smooth");
        Assert.Equal("mygame", key.Namespace);
        Assert.Equal("stone/smooth", key.Path);
        Assert.Equal("mygame:stone/smooth", key.Value);
    }

    [Test]
    public void TryParseRejectsInvalidText()
    {
        Assert.False(ResourceKey.TryParse(null, out _));
        Assert.False(ResourceKey.TryParse("NoColon", out _));
        Assert.False(ResourceKey.TryParse("Bad:Upper", out _));
        Assert.False(ResourceKey.TryParse(":path", out _));
        Assert.False(ResourceKey.TryParse("ns:../escape", out _));
        Assert.False(ResourceKey.TryParse("ns:" + new string('a', 200), out _));
    }

    [Test]
    public void CreateAcceptsValidParts()
    {
        ResourceKey key = ResourceKey.Create("core", "dirt");
        Assert.True(key.IsValid);
        Assert.Equal("core:dirt", key.ToString());
    }

    [Test]
    public void EqualityIsOrdinal()
    {
        Assert.True(ResourceKey.Parse("a:b") == ResourceKey.Parse("a:b"));
        Assert.NotEqual(ResourceKey.Parse("a:b"), ResourceKey.Parse("a:c"));
        Assert.True(ResourceKey.Parse("a:b").CompareTo(ResourceKey.Parse("a:c")) < 0);
    }

    [Test]
    public void DefaultKeyIsInvalid()
    {
        Assert.False(default(ResourceKey).IsValid);
    }
}
