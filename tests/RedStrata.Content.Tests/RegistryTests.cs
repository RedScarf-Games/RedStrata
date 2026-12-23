using System;
using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Tests for <see cref="Registry{T}"/> id assignment and tags.</summary>
public sealed class RegistryTests
{
    [Test]
    public void RegisterAssignsSequentialIds()
    {
        var reg = new Registry<string>("test");
        Assert.Equal(0, reg.Register(ResourceKey.Parse("a:one"), "1"));
        Assert.Equal(1, reg.Register(ResourceKey.Parse("a:two"), "2"));
        Assert.Equal(2, reg.Count);
        Assert.Equal("2", reg[1]);
        Assert.Equal("a:two", reg.KeyOf(1).Value);
    }

    [Test]
    public void TryRegisterRejectsDuplicates()
    {
        var reg = new Registry<string>();
        Assert.True(reg.TryRegister(ResourceKey.Parse("a:x"), "v", out int id));
        Assert.Equal(0, id);
        Assert.False(reg.TryRegister(ResourceKey.Parse("a:x"), "other", out _));
        Assert.Equal(1, reg.Count);
    }

    [Test]
    public void LookupByKeyAndId()
    {
        var reg = new Registry<string>();
        reg.Register(ResourceKey.Parse("a:x"), "v");
        Assert.True(reg.TryGetValue(ResourceKey.Parse("a:x"), out string? value));
        Assert.Equal("v", value);
        Assert.True(reg.TryGetId(ResourceKey.Parse("a:x"), out int id));
        Assert.Equal(0, id);
        Assert.False(reg.TryGetId(ResourceKey.Parse("a:missing"), out _));
    }

    [Test]
    public void TagResolvesAfterFreeze()
    {
        var reg = new Registry<string>();
        reg.Register(ResourceKey.Parse("a:x"), "x");
        reg.Register(ResourceKey.Parse("a:y"), "y");
        reg.AddTagMember(ResourceKey.Parse("a:group"), "a:x");
        reg.AddTagMember(ResourceKey.Parse("a:group"), "a:y");
        reg.Freeze();
        Assert.True(reg.IsFrozen);
        Assert.True(reg.TryGetTag(ResourceKey.Parse("a:group"), out ReadOnlyMemory<int> ids));
        Assert.Equal(2, ids.Length);
    }

    [Test]
    public void TagCycleIsRejected()
    {
        var reg = new Registry<string>();
        reg.Register(ResourceKey.Parse("a:x"), "x");
        reg.AddTagMember(ResourceKey.Parse("a:t1"), "a:t2");
        reg.AddTagMember(ResourceKey.Parse("a:t2"), "a:t1");
        var diag = new ContentDiagnostics();
        reg.Freeze(diag);
        Assert.True(diag.HasErrors);
    }

    [Test]
    public void TryGetTagThrowsBeforeFreeze()
    {
        var reg = new Registry<string>();
        Assert.Throws<InvalidOperationException>(() => { reg.TryGetTag(ResourceKey.Parse("a:t"), out _); });
    }
}
