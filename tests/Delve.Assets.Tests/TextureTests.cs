using System;
using System.Collections.Generic;
using System.IO;
using Delve.Assets;
using Delve.Game;
using RedStrata.Assets.Images;
using RedStrata.Testing;

namespace Delve.Assets.Tests;

public sealed class TextureTests
{
    [Test]
    public void TextureBuildIsDeterministic()
    {
        Assert.SequenceEqual(DelveAssetSet.Build().Rgba, DelveAssetSet.Build().Rgba);
    }

    [Test]
    public void TextureLayersAreUniqueAndSized()
    {
        var seen = new HashSet<string>();
        foreach (string name in DelveAtlas.Layers)
        {
            Assert.True(seen.Add(name), "duplicate " + name);
            Assert.Equal(DelveAtlas.IndexOf(name), Array.IndexOf(DelveAtlas.Layers, name));
        }
        Assert.Equal(-1, DelveAtlas.IndexOf("block/nope"));
        DelveAssetSet set = DelveAssetSet.Build();
        Assert.Equal(DelveAtlas.Layers.Length * 16 * 16 * 4, set.Rgba.Length);
        Assert.Equal(DelveAtlas.Layers.Length, set.LayerCount);
    }

    [Test]
    public void TextureContentNamesExistInAtlas()
    {
        DelveContent content = DelveContent.Create();
        for (int i = 0; i < content.Blocks.Length; i++)
        {
            BlockTextures t = content.Blocks[i].Textures;
            foreach (string n in new[] { t.Top, t.Side, t.Bottom })
            {
                Assert.True(DelveAtlas.IndexOf(n) >= 0, "missing block texture " + n);
            }
        }
        for (int i = 0; i < content.Items.Length; i++)
        {
            string icon = content.Items[i].Icon;
            Assert.True(DelveAtlas.IndexOf(icon) >= 0, "missing icon " + icon);
        }
        foreach (string m in new[] { "hare", "grazer", "crawler", "gloom", "ember_imp" })
        {
            foreach (string p in new[] { "skin", "face", "accent" })
            {
                Assert.True(DelveAtlas.IndexOf("mob/" + m + "_" + p) >= 0, m + p);
            }
        }
    }

    [Test]
    public void TexturePngRoundTrips()
    {
        DelveAssetSet set = DelveAssetSet.Build();
        foreach (int i in new[] { 1, DelveAtlas.IndexOf("item/iron_pickaxe"), DelveAtlas.Layers.Length - 1 })
        {
            var ms = new MemoryStream();
            Png.Write(ms, 16, 16, set.Layer(i));
            RgbaImage img = Png.Decode(ms.ToArray());
            Assert.Equal(16, img.Width);
            Assert.Equal(16, img.Height);
            Assert.SequenceEqual(set.Layer(i).ToArray(), img.Pixels);
        }
    }

    [Test]
    public void TextureWriteProducesManifest()
    {
        string dir = Path.Combine(Path.GetTempPath(), "delve-tex-" + Guid.NewGuid().ToString("N"));
        try
        {
            DelveAssetSet.Build().WriteTextures(dir);
            string json = File.ReadAllText(Path.Combine(dir, "textures", "atlas.texarray.json"));
            int count = 0;
            foreach (string name in DelveAtlas.Layers)
            {
                Assert.True(json.Contains("\"" + name + ".png\""), name);
                Assert.True(File.Exists(Path.Combine(dir, "textures", name + ".png")), name);
                count++;
            }
            Assert.Equal(DelveAtlas.Layers.Length, count);
            Assert.True(json.Contains("\"srgb\":true"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Test]
    public void TextureTransparencyIsAsExpected()
    {
        DelveAssetSet set = DelveAssetSet.Build();
        Assert.True(TransparentCount(set, "block/leaves") > 0, "leaves");
        Assert.True(TransparentCount(set, "block/torch") > 0, "torch");
        Assert.True(TransparentCount(set, "block/glass") > 0, "glass");
        foreach (string n in new[] { "block/dirt", "block/limestone", "block/slate", "block/basalt", "block/sandstone_side", "block/cobble", "block/coal_ore", "block/bedrock" })
        {
            Assert.Equal(0, TransparentCount(set, n), n);
        }
    }

    private static int TransparentCount(DelveAssetSet set, string name)
    {
        ReadOnlySpan<byte> l = set.Layer(DelveAtlas.IndexOf(name));
        int n = 0;
        for (int i = 3; i < l.Length; i += 4) if (l[i] == 0) n++;
        return n;
    }
}
