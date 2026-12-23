using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary><see cref="AssetPack"/> over paks cooked in the test.</summary>
public sealed class AssetsPackTests
{
    private static byte[] Cook(AssetsTestTree tree, PlatformProfile platform)
    {
        tree.Write("tex/a.png", AssetsTestTree.SmallPng());
        tree.Write("audio/beep.wav", AssetsTestTree.Wav(3000));
        using var jobs = new JobScheduler(2);
        CookReport report = AssetsTestTree.MakeCooker(null, platform, jobs).Cook(tree.Root);
        Assert.Equal(0, report.Failed);
        var inputs = new List<PakInput>();
        foreach (CookedAsset asset in report.Assets)
        {
            inputs.Add(new PakInput(asset.Path, asset.FourCC, asset.Compression, asset.Data, asset.DependencyIds));
        }
        return RsPakWriter.Build(inputs);
    }

    private static string Save(AssetsTestTree tree, byte[] pak)
    {
        tree.Write("out.rspak", pak);
        return Path.Combine(tree.Root, "out.rspak");
    }

    private static void Expect(Action action, string fragment)
    {
        try
        {
            action();
        }
        catch (WireFormatException ex)
        {
            Assert.True(ex.Message.Contains(fragment, StringComparison.Ordinal), ex.Message);
            return;
        }
        Assert.True(false, "expected WireFormatException");
    }

    [Test]
    public void PackLoadsCookedTextureAndSound()
    {
        foreach (PlatformProfile platform in new[] { PlatformProfile.Desktop, PlatformProfile.Switch })
        {
            using var tree = new AssetsTestTree();
            using AssetPack pack = AssetPack.Open(Save(tree, Cook(tree, platform)));
            Assert.True(pack.Contains("tex/a.png"));
            Assert.True(pack.Contains("Audio\\Beep.wav"));
            Assert.False(pack.Contains("tex/b.png"));
            TextureData texture = pack.LoadTexture("tex/a.png");
            Assert.Equal(2, texture.Width);
            Assert.Equal(2, texture.MipCount);
            PcmAudioData sound = pack.LoadSound("audio/beep.wav");
            Assert.Equal(3000, sound.FrameCount);
            Assert.Equal((short)100, sound.Samples[1]);
        }
    }

    [Test]
    public void PackNamesMissingAndWronglyTypedAssets()
    {
        using var tree = new AssetsTestTree();
        using AssetPack pack = AssetPack.Open(Save(tree, Cook(tree, PlatformProfile.Desktop)));
        Expect(() => pack.LoadTexture("tex/none.png"), "tex/none.png");
        Expect(() => pack.LoadSound("tex/a.png"), "tex/a.png");
        Expect(() => pack.LoadTexture("audio/beep.wav"), "audio/beep.wav");
    }

    [Test]
    public void PackRejectsDamagedBlobs()
    {
        foreach (PakCompression compression in new[] { PakCompression.None, PakCompression.Deflate, PakCompression.Brotli })
        {
            using var tree = new AssetsTestTree();
            var payload = new byte[4096];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 11);
            byte[] bytes = RsPakWriter.Build([new PakInput("blob.bin", AssetTypes.Raw, compression, payload)]);
            using (RsPakFile file = RsPakFile.FromBytes(bytes))
            {
                PakEntryInfo entry = file.GetInfo(0);
                Assert.Equal(compression, entry.Compression);
                for (int i = 0; i < Math.Min(8, entry.StoredSize); i++) bytes[entry.DataOffset + i] ^= 0x5A;
            }
            using AssetPack pack = AssetPack.Open(Save(tree, bytes));
            Expect(() => pack.Load("blob.bin", new RawLoader()), "blob.bin");
        }
    }

    [Test]
    public void PackRejectsPayloadTheLoaderCannotParse()
    {
        using var tree = new AssetsTestTree();
        byte[] bytes = RsPakWriter.Build([new PakInput("bad.tex", AssetTypes.Texture, PakCompression.None, new byte[5])]);
        using AssetPack pack = AssetPack.Open(Save(tree, bytes));
        Expect(() => pack.LoadTexture("bad.tex"), "bad.tex");
    }

    [Test]
    public void PackRejectsTruncatedAndCorruptedFiles()
    {
        using var tree = new AssetsTestTree();
        byte[] pak = Cook(tree, PlatformProfile.Desktop);
        foreach (int length in new[] { 0, 1, 63, 64, 100, pak.Length - 1 })
        {
            string path = Save(tree, pak[..length]);
            Assert.Throws<WireFormatException>(() => AssetPack.Open(path).Dispose());
        }
        pak[70] ^= 1; // Table of contents.
        string corrupted = Save(tree, pak);
        Assert.Throws<WireFormatException>(() => AssetPack.Open(corrupted).Dispose());
    }

    [Test]
    public void PackCannotBeUsedAfterDispose()
    {
        using var tree = new AssetsTestTree();
        AssetPack pack = AssetPack.Open(Save(tree, Cook(tree, PlatformProfile.Desktop)));
        pack.Dispose();
        pack.Dispose();
        Assert.Throws<ObjectDisposedException>(() => pack.Contains("tex/a.png"));
        Assert.Throws<ObjectDisposedException>(() => pack.LoadTexture("tex/a.png"));
    }
}
