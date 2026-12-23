using System;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Tests for persisted id maps: assignment, merge, remap, serialization.</summary>
public sealed class IdMapTests
{
    private static ResourceKey K(string text) => ResourceKey.Parse(text);

    [Test]
    public void GetOrAssignIsStable()
    {
        var map = new IdMap();
        int a = map.GetOrAssign(K("a:one"));
        int b = map.GetOrAssign(K("a:two"));
        Assert.NotEqual(a, b);
        Assert.Equal(a, map.GetOrAssign(K("a:one")));
        Assert.Equal(2, map.Count);
        Assert.True(map.TryGetKey(b, out ResourceKey key));
        Assert.Equal("a:two", key.Value);
    }

    [Test]
    public void MergeKeepsExistingIdsAndAppendsNew()
    {
        var persisted = new IdMap();
        int oldId = persisted.GetOrAssign(K("a:kept"));
        IdMergeResult result = IdMap.Merge(persisted, [K("a:kept"), K("a:new")]);
        Assert.True(result.Map.TryGetId(K("a:kept"), out int keptId));
        Assert.Equal(oldId, keptId);
        Assert.Equal(1, result.Added.Count);
        Assert.Equal("a:new", result.Added[0].Value);
        Assert.Equal(0, result.Missing.Count);
    }

    [Test]
    public void MergeReportsMissingKeys()
    {
        var persisted = new IdMap();
        persisted.GetOrAssign(K("a:gone"));
        IdMergeResult result = IdMap.Merge(persisted, [K("a:other")]);
        Assert.Equal(1, result.Missing.Count);
        Assert.Equal("a:gone", result.Missing[0].Value);
    }

    [Test]
    public void BuildRemapMapsOldIdsToNewIds()
    {
        var from = new IdMap();
        from.GetOrAssign(K("a:x"));
        from.GetOrAssign(K("a:y"));
        var to = new IdMap();
        to.GetOrAssign(K("a:y"));
        to.GetOrAssign(K("a:x"));
        int[] remap = IdMap.BuildRemap(from, to);
        Assert.Equal(1, remap[0]);
        Assert.Equal(0, remap[1]);
    }

    [Test]
    public void SerializeRoundTripPreservesEntriesAndHash()
    {
        var map = new IdMap();
        map.GetOrAssign(K("a:one"));
        map.GetOrAssign(K("b:two"));
        byte[] data = map.Serialize();
        IdMap back = IdMap.Deserialize(data);
        Assert.Equal(2, back.Count);
        Assert.True(back.TryGetId(K("b:two"), out int id));
        Assert.Equal(1, id);
        Assert.Equal(map.ContentHash(), back.ContentHash());
    }

    [Test]
    public void DeserializeRejectsCorruptChecksum()
    {
        var map = new IdMap();
        map.GetOrAssign(K("a:one"));
        byte[] data = map.Serialize();
        data[^1] ^= 0xFF;
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void DeserializeRejectsBadMagic()
    {
        byte[] data = new IdMap().Serialize();
        data[0] = (byte)'X';
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void DeserializeRejectsTruncatedInput()
    {
        byte[] data = new IdMap().Serialize();
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data.AsSpan(0, 4).ToArray()); });
    }
}
