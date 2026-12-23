using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>Assets of a downloaded project must not reach files outside the source folder.</summary>
public sealed class AssetsPathSafetyTests
{
    [Test]
    public void AbsolutePathsAreRejected()
    {
        foreach (string path in new[] { "C:/x.png", "C:x.png", "/C:/x.png", "a/../C:/x.png", "a.png:stream", "../x.png", "a/../../x.png", "", "." })
            Assert.Throws<AssetProcessException>(() => ProcessContext.NormalizeRelative(path), path);
        Assert.Equal("b/c.png", ProcessContext.NormalizeRelative("\\a\\..//b/./c.png"));
    }

    [Test]
    public void DependenciesOutsideTheSourceFolderAreNotRead()
    {
        using var outside = new AssetsTestTree();
        using var t = new AssetsTestTree();
        outside.Write("secret.glsl", "secret");
        outside.Write("secret.png", AssetsTestTree.SmallPng());
        string folder = outside.Root.Replace('\\', '/');
        t.Write("in.png", AssetsTestTree.SmallPng());
        t.Write("absolute.frag", $"#include \"{folder}/secret.glsl\"\n");
        t.Write("absolute.texarray.json", $$"""{ "layers": ["{{folder}}/secret.png"] }""");
        t.Write("linked.frag", "#include \"link/secret.glsl\"\n");
        t.Write("good.texarray.json", """{ "layers": ["in.png"] }""");
        CreateLink(Path.Combine(t.Root, "link"), outside.Root);
        Assert.True(File.Exists(Path.Combine(t.Root, "link", "secret.glsl")), "the link works");

        using var jobs = new JobScheduler(2);
        AssetCooker cooker = AssetsTestTree.MakeCooker(t.Cache, PlatformProfile.Desktop, jobs);
        foreach (string path in new[] { "absolute.frag", "absolute.texarray.json", "linked.frag", "link/secret.png" })
            Assert.Throws<AssetProcessException>(() => cooker.CookFile(t.Root, path), path);
        Assert.False(Directory.Exists(t.Cache) && Directory.EnumerateFiles(t.Cache, "*", SearchOption.AllDirectories).Any(), "nothing of them is cached");
        Assert.False(cooker.CookFile(t.Root, "good.texarray.json").CacheHit);
        Assert.True(cooker.CookFile(t.Root, "good.texarray.json").CacheHit);
        Directory.Delete(Path.Combine(t.Root, "link"));
    }

    [Test]
    public void OversizedTextureArraysAreNotDecoded()
    {
        using var t = new AssetsTestTree();
        byte[] png = AssetsTestTree.SmallPng();
        t.Write("small.png", png);
        // Only the header is changed, so decoding would report a bad checksum instead.
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 16384);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 16384);
        t.Write("huge.png", png);
        t.Write("huge.texarray.json", """{ "layers": ["huge.png", "huge.png"] }""");
        t.Write("mixed.texarray.json", """{ "layers": ["small.png", "huge.png"] }""");
        t.Write("ok.texarray.json", """{ "layers": ["small.png", "small.png"] }""");
        using var jobs = new JobScheduler(1);
        AssetCooker cooker = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs);
        Assert.True(Error("huge.texarray.json").Contains("too large for one texture"));
        Assert.True(Error("mixed.texarray.json").Contains("too large for one texture"));
        Assert.True(cooker.CookFile(t.Root, "ok.texarray.json").Data.Length > 32);

        string Error(string path)
        {
            try
            {
                cooker.CookFile(t.Root, path);
                return "";
            }
            catch (AssetProcessException e)
            {
                return e.Message;
            }
        }
    }

    [Test]
    public void CacheEntriesCannotProbeOutsideTheSourceFolder()
    {
        using var outside = new AssetsTestTree();
        using var t = new AssetsTestTree();
        outside.Write("secret.png", new byte[] { 1 });
        t.Write("a.png", new byte[] { 1 });
        string name = Path.GetFileName(outside.Root);
        CreateLink(Path.Combine(t.Root, "link"), outside.Root);
        foreach (string path in new[] { outside.Root.Replace('\\', '/') + "/secret.png", $"../{name}/secret.png", "link/secret.png" })
            Assert.Throws<AssetProcessException>(() => ProcessContext.Probe(t.Root, path), path);
        Assert.True(ProcessContext.Probe(t.Root, "a.png").Found);
        Assert.False(ProcessContext.Probe(t.Root, "none/b.png").Found);
        Directory.Delete(Path.Combine(t.Root, "link"));
    }

    /// <summary>Windows only lets administrators create symbolic links, but everybody may create junctions.</summary>
    private static void CreateLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", link, target }, CreateNoWindow = true })!;
        process.WaitForExit();
    }
}
