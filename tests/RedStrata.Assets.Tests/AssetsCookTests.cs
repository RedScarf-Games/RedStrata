using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>Cook determinism, caching, dependency invalidation, processor selection and platform profiles.</summary>
public sealed class AssetsCookTests
{
    private static Dictionary<string, byte[]> DataByPath(CookReport report)
    {
        var map = new Dictionary<string, byte[]>();
        foreach (CookedAsset a in report.Assets) map[a.Path] = a.Data;
        return map;
    }

    private static void SeedMixedTree(AssetsTestTree t)
    {
        t.Write("data/config.json", "{ \"name\" : \"redstrata\",  \"n\": [1, 2, 3] }");
        t.Write("raw/blob.bin", new byte[] { 1, 2, 3, 4, 5 });
        t.Write("tex/a.png", AssetsTestTree.SmallPng());
        t.Write("tex/a.lin.png", AssetsTestTree.SmallPng());
        t.Write("audio/beep.wav", AssetsTestTree.Wav(8));
        t.Write("model/cube.vox", AssetsTestTree.Vox());
        t.Write("shaders/common.glsl", "float f() { return 1.0; }\n");
        t.Write("shaders/main.frag", "#include \"common.glsl\"\nvoid main() {}\n");
        t.Write("text/strings.ftl", "greeting=hello\nfarewell=bye\n");
    }

    [Test]
    public void CookingTwiceProducesByteIdenticalOutput()
    {
        using var t = new AssetsTestTree();
        SeedMixedTree(t);
        using var jobs = new JobScheduler(4);
        var first = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs).Cook(t.Root);
        var second = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs).Cook(t.Root);
        Assert.Equal(0, first.Failed);
        Assert.Equal(first.Assets.Count, second.Assets.Count);
        Dictionary<string, byte[]> a = DataByPath(first);
        Dictionary<string, byte[]> b = DataByPath(second);
        foreach (KeyValuePair<string, byte[]> kv in a)
        {
            Assert.True(b.ContainsKey(kv.Key), "missing " + kv.Key);
            Assert.SequenceEqual(kv.Value, b[kv.Key]);
        }
    }

    [Test]
    public void SecondCookReportsCacheHits()
    {
        using var t = new AssetsTestTree();
        SeedMixedTree(t);
        using var jobs = new JobScheduler(2);
        var cooker = AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs);
        CookReport first = cooker.Cook(t.Root);
        Assert.Equal(0, first.Failed);
        Assert.True(first.Assets.All(a => !a.CacheHit), "first cook should not hit");
        CookReport second = AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs).Cook(t.Root);
        Assert.Equal(0, second.Failed);
        Assert.Equal(0, second.Cooked);
        Assert.True(second.Assets.All(a => a.CacheHit), "second cook should be all cache hits");
    }

    [Test]
    public void ModifyingDependencyRecooksOnlyDependentsAndSelf()
    {
        using var t = new AssetsTestTree();
        SeedMixedTree(t);
        using var jobs = new JobScheduler(2);
        AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs).Cook(t.Root);

        t.Write("shaders/common.glsl", "float f() { return 2.0; }\n");
        CookReport report = AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs).Cook(t.Root);
        Assert.Equal(0, report.Failed);
        CookedAsset frag = report.Assets.Single(a => a.Path.EndsWith("main.frag", StringComparison.Ordinal));
        CookedAsset common = report.Assets.Single(a => a.Path.EndsWith("common.glsl", StringComparison.Ordinal));
        Assert.False(frag.CacheHit, "dependent must recook");
        Assert.False(common.CacheHit, "modified file must recook");
        foreach (CookedAsset other in report.Assets)
        {
            if (other.Path.EndsWith("main.frag", StringComparison.Ordinal) || other.Path.EndsWith("common.glsl", StringComparison.Ordinal)) continue;
            Assert.True(other.CacheHit, "unrelated asset recooked: " + other.Path);
        }
    }

    [Test]
    public void ModifyingUnrelatedFileRecooksOnlyThatFile()
    {
        using var t = new AssetsTestTree();
        SeedMixedTree(t);
        using var jobs = new JobScheduler(2);
        AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs).Cook(t.Root);
        t.Write("text/strings.ftl", "greeting=hi\n");
        CookReport report = AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs).Cook(t.Root);
        Assert.Equal(1, report.Cooked);
        Assert.False(report.Assets.Single(a => a.Path.EndsWith("strings.ftl", StringComparison.Ordinal)).CacheHit);
    }

    [Test]
    public void RegistrySelectsProcessorByExtension()
    {
        ProcessorRegistry r = ProcessorRegistry.CreateDefault();
        Assert.Equal("png-texture-linear", r.Find("tex/a.lin.png")!.Id);
        Assert.Equal("png-texture-srgb", r.Find("tex/a.png")!.Id);
        Assert.Equal("texarray", r.Find("tex/stack.texarray.json")!.Id);
        Assert.Equal("json-minify", r.Find("data/x.json")!.Id);
        Assert.Equal("vox-model", r.Find("model/cube.vox")!.Id);
        Assert.Equal("wav-pcm16", r.Find("audio/beep.wav")!.Id);
        Assert.Equal("glsl-include", r.Find("shaders/main.frag")!.Id);
        Assert.Equal("ftl-string-table", r.Find("text/strings.FTL")!.Id);
        Assert.Equal("raw", r.Find("raw/blob.bin")!.Id);
        Assert.Null(r.Find("notes/readme.unknown"));
    }

    [Test]
    public void CookFileRejectsUnknownExtension()
    {
        using var t = new AssetsTestTree();
        t.Write("notes/readme.unknown", "x");
        using var jobs = new JobScheduler(1);
        var cooker = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs);
        Assert.Throws<AssetProcessException>(() => cooker.CookFile(t.Root, "notes/readme.unknown"));
    }

    [Test]
    public void HappyPathProcessorsProduceOutput()
    {
        using var t = new AssetsTestTree();
        SeedMixedTree(t);
        t.Write("tex/stack.texarray.json", "{\"srgb\": true, \"layers\": [\"a.png\", \"a.png\"]}");
        using var jobs = new JobScheduler(2);
        CookReport report = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs).Cook(t.Root);
        Assert.True(report.Failed == 0, string.Join("; ", report.Errors.Select(e => e.Path + ": " + e.Message)));
        foreach (CookedAsset a in report.Assets)
        {
            Assert.True(a.Data.Length > 0, "empty output for " + a.Path);
        }
        Assert.True(report.Assets.Any(a => a.Path.EndsWith("stack.texarray.json", StringComparison.Ordinal)));
    }

    [Test]
    public void MalformedInputsReportDiagnosticsWithoutCrashing()
    {
        using var t = new AssetsTestTree();
        t.Write("bad/broken.json", "{ not json");
        t.Write("bad/broken.png", Encoding.ASCII.GetBytes("definitely not a png"));
        t.Write("bad/broken.wav", Encoding.ASCII.GetBytes("RIFX junk junk junk"));
        t.Write("bad/broken.vox", Encoding.ASCII.GetBytes("nope"));
        t.Write("bad/broken.ftl", "line without equals\n");
        t.Write("bad/broken.frag", "#include \"missing.glsl\"\n");
        t.Write("bad/broken.texarray.json", "{ \"layers\": ");
        using var jobs = new JobScheduler(2);
        CookReport report = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs).Cook(t.Root);
        Assert.Equal(7, report.Failed);
        foreach (string name in new[] { "broken.json", "broken.png", "broken.wav", "broken.vox", "broken.ftl", "broken.frag", "broken.texarray.json" })
        {
            Assert.True(report.Errors.Any(e => e.Path.EndsWith(name, StringComparison.Ordinal) && e.Message.Length > 0), "no diagnostic for " + name);
        }
    }

    [Test]
    public void PlatformProfilesRecordTheirCompression()
    {
        using var t = new AssetsTestTree();
        t.Write("data/config.json", "{ \"name\" : \"redstrata\" }");
        using var jobs = new JobScheduler(1);
        CookedAsset desktop = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs).CookFile(t.Root, "data/config.json");
        CookedAsset android = AssetsTestTree.MakeCooker(null, PlatformProfile.Android, jobs).CookFile(t.Root, "data/config.json");
        Assert.Equal(PlatformProfile.Desktop.Compression, desktop.Compression);
        Assert.Equal(PlatformProfile.Android.Compression, android.Compression);
        Assert.NotEqual(desktop.Compression, android.Compression);
        Assert.Equal(PlatformProfile.Switch.Compression, PlatformProfile.Find("switch")!.Compression);
    }
}
