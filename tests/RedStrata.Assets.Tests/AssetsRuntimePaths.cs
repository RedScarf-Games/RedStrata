using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Assets;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

public sealed class AssetsRuntimePathTests
{
    [Test]
    public void AssetsRuntimeNormalizeConvertsSeparatorsAndCase()
    {
        Assert.Equal("textures/hero.png", AssetId.NormalizePath("Textures\\Hero.PNG"));
    }

    [Test]
    public void AssetsRuntimeNormalizeStripsLeadingDotSlashAndSlash()
    {
        Assert.Equal("models/rock.vxm", AssetId.NormalizePath("./models/rock.vxm"));
        Assert.Equal("models/rock.vxm", AssetId.NormalizePath("/models/rock.vxm"));
        Assert.Equal("models/rock.vxm", AssetId.NormalizePath("  models/rock.vxm  "));
    }

    [Test]
    public void AssetsRuntimeFromPathIsCaseAndSeparatorInsensitive()
    {
        var a = AssetId.FromPath("Textures\\Hero.png");
        var b = AssetId.FromPath("./textures/hero.PNG");
        Assert.Equal(a, b);
        Assert.NotEqual(a, AssetId.FromPath("textures/hero2.png"));
    }

    [Test]
    public void AssetsRuntimeFromPathIsStableAcrossCalls()
    {
        Assert.Equal(AssetId.FromPath("a/b/c.json"), AssetId.FromPath("a/b/c.json"));
    }

    [Test]
    public void AssetsRuntimeAssetTypeCodesRoundTrip()
    {
        Assert.Equal("TEX ", AssetTypes.ToCode(AssetTypes.Texture));
        Assert.Equal(AssetTypes.Shader, AssetTypes.FromCode("GLSL"));
        Assert.Equal(AssetTypes.Json, AssetTypes.FromCode(AssetTypes.ToCode(AssetTypes.Json)));
    }
}

public sealed class AssetsRuntimePakSourceTests
{
    private static RsPakFile BuildPak(out byte[] payload)
    {
        payload = new byte[300];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 7);
        var inputs = new List<PakInput>
        {
            new("ui/font.bin", AssetTypes.Raw, PakCompression.None, payload),
            new("text/en.json", AssetTypes.Json, PakCompression.Deflate, Encoding.UTF8.GetBytes(new string('x', 2000))),
        };
        return RsPakFile.FromBytes(RsPakWriter.Build(inputs), "runtime-test");
    }

    [Test]
    public void AssetsRuntimePakFindsEntryByPathAndReadsBytes()
    {
        using var pak = BuildPak(out var payload);
        using var source = new PakAssetSource(pak, "pak", 0);

        Assert.True(source.TryFind(AssetId.FromPath("UI/Font.bin"), out var info));
        Assert.NotNull(info);
        Assert.Equal(AssetTypes.Raw, info!.FourCC);
        Assert.Equal(payload.Length, info.RawSize);
        Assert.SequenceEqual(payload, source.Read(info, out var owned).ToArray());
        Assert.Null(owned);
    }

    [Test]
    public void AssetsRuntimePakReadsCompressedEntry()
    {
        using var pak = BuildPak(out _);
        using var source = new PakAssetSource(pak, "pak", 0);

        Assert.True(source.TryFind(AssetId.FromPath("text/en.json"), out var info));
        var bytes = source.Read(info!, out var owned).ToArray();
        Assert.NotNull(owned);
        Assert.Equal(2000, bytes.Length);
        Assert.Equal((byte)'x', bytes[1999]);
    }

    [Test]
    public void AssetsRuntimePakMissingPathReturnsFalse()
    {
        using var pak = BuildPak(out _);
        using var source = new PakAssetSource(pak, "pak", 0);

        Assert.False(source.TryFind(AssetId.FromPath("ui/missing.bin"), out var info));
        Assert.Null(info);
    }

    [Test]
    public void AssetsRuntimePakRejectsForeignInfoOnRead()
    {
        using var pakA = BuildPak(out _);
        using var pakB = BuildPak(out _);
        using var sourceA = new PakAssetSource(pakA, "a", 0);
        using var sourceB = new PakAssetSource(pakB, "b", 0);

        sourceA.TryFind(AssetId.FromPath("ui/font.bin"), out var info);
        Assert.Throws<ArgumentException>(() => sourceB.Read(info!, out _));
    }

    [Test]
    public void AssetsRuntimePakExposesNameAndPriority()
    {
        using var pak = BuildPak(out _);
        using var source = new PakAssetSource(pak, "base", 5);
        Assert.Equal("base", source.Name);
        Assert.Equal(5, source.Priority);
    }
}

public sealed class AssetsRuntimeDatabaseTests
{
    [Test]
    public void AssetsRuntimeHigherPriorityWinsOnConflict()
    {
        using var db = new AssetDatabase();
        var low = new MemSource("low", 0);
        var high = new MemSource("high", 10);
        low.Add("cfg/a.json", AssetTypes.Json, Encoding.UTF8.GetBytes("{}"));
        high.Add("cfg/a.json", AssetTypes.Json, Encoding.UTF8.GetBytes("{\"o\":1}"));

        db.Mount(low);
        db.Mount(high);

        Assert.True(db.TryFind(AssetId.FromPath("cfg/a.json"), out var info));
        Assert.Equal("high", info!.Source.Name);
        Assert.Equal(2, db.Sources.Count);
        Assert.True(db.Sources[0] == high);
    }

    [Test]
    public void AssetsRuntimeFallsBackToLowerPriorityWhenHighLacksAsset()
    {
        using var db = new AssetDatabase();
        var low = new MemSource("low", 0);
        var high = new MemSource("high", 10);
        low.Add("only/low.raw", AssetTypes.Raw, new byte[] { 1 });
        db.Mount(high);
        db.Mount(low);

        Assert.True(db.TryFind(AssetId.FromPath("only/low.raw"), out var info));
        Assert.Equal("low", info!.Source.Name);
        Assert.False(db.TryFind(AssetId.FromPath("nothing.raw"), out _));
    }

    [Test]
    public void AssetsRuntimeDuplicateMountThrows()
    {
        using var db = new AssetDatabase();
        var src = new MemSource("s", 0);
        db.Mount(src);
        Assert.Throws<InvalidOperationException>(() => db.Mount(src));
    }

    [Test]
    public void AssetsRuntimeUnmountRemovesSourceWithoutDisposing()
    {
        var db = new AssetDatabase();
        var src = new MemSource("s", 0);
        src.Add("x.raw", AssetTypes.Raw, new byte[] { 1 });
        db.Mount(src);

        Assert.True(db.Unmount(src));
        Assert.False(db.Unmount(src));
        Assert.False(db.TryFind(AssetId.FromPath("x.raw"), out _));
        Assert.Equal(0, src.DisposeCount);
        db.Dispose();
    }

    [Test]
    public void AssetsRuntimeDatabaseDisposeDisposesSources()
    {
        var db = new AssetDatabase();
        var src = new MemSource("s", 0);
        db.Mount(src);
        db.Dispose();
        Assert.Equal(1, src.DisposeCount);
    }

    [Test]
    public void AssetsRuntimeForwardsSourceChangedEvent()
    {
        using var db = new AssetDatabase();
        var src = new MemSource("s", 0);
        var id = AssetId.FromPath("hot.raw");
        src.Add("hot.raw", AssetTypes.Raw, new byte[] { 1 });
        db.Mount(src);

        var seen = new List<AssetId>();
        db.Changed += seen.Add;
        src.Raise(id);

        Assert.Equal(1, seen.Count);
        Assert.Equal(id, seen[0]);
    }
}
