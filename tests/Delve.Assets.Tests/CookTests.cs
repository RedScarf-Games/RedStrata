using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.IO;
using RedStrata.Core.Jobs;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace Delve.Assets.Tests;

public class CookTests
{
    private static string CookToTemp(out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "delve-cook-" + Guid.NewGuid().ToString("N"));
        DelveAssetSet.Build().WriteTextures(dir);
        DelveSoundBank.Build().WriteSounds(dir);
        using var jobs = new JobScheduler(2, "cook-tests");
        var cooker = new AssetCooker(ProcessorRegistry.CreateDefault(), PlatformProfile.Desktop, jobs, null);
        CookReport report = cooker.Cook(dir);
        Assert.Equal(0, report.Errors.Count);
        var inputs = new List<PakInput>();
        foreach (CookedAsset a in report.Assets)
            inputs.Add(new PakInput(a.Path, a.FourCC, a.Compression, a.Data, a.DependencyIds));
        string pak = Path.Combine(dir, "test.rspak");
        // The pak lives outside the cooked source tree so it is never re-cooked.
        pak = Path.Combine(Path.GetTempPath(), "delve-cook-" + Guid.NewGuid().ToString("N") + ".rspak");
        RsPakWriter.Write(new PhysicalFileSystem(), pak, inputs);
        return pak;
    }

    [Test(Category = "slow")]
    public void CookedPakLoadsAndMatchesGenerated()
    {
        string pak = CookToTemp(out string dir);
        try
        {
            DelveAssets cooked = DelveAssets.Load(pak);
            Assert.True(cooked.Atlas.MipCount > 1, "mips");
            DelveAssetSet set = DelveAssetSet.Build();
            for (int i = 0; i < set.LayerCount; i++) Assert.True(set.Layer(i).SequenceEqual(cooked.Atlas.GetMip(i, 0)), DelveAtlas.Layers[i]);
            AssertSounds(cooked);
        }
        finally
        {
            Directory.Delete(dir, true);
            File.Delete(pak);
        }
    }

    [Test(Category = "slow")]
    public void TruncatedPakFailsWithoutThrowing()
    {
        string pak = CookToTemp(out string dir);
        try
        {
            byte[] all = File.ReadAllBytes(pak);
            string cut = pak + ".cut";
            File.WriteAllBytes(cut, all.AsSpan(0, all.Length / 2).ToArray());
            Assert.Throws<WireFormatException>(() => DelveAssets.Load(cut));
            File.Delete(cut);
        }
        finally
        {
            Directory.Delete(dir, true);
            File.Delete(pak);
        }
    }

    [Test]
    public void AMissingPakIsAnIoError()
    {
        Assert.Throws<FileNotFoundException>(() => DelveAssets.Load(Path.Combine(Path.GetTempPath(), "no-such.rspak")));
    }

    [Test(Category = "slow")]
    public void GeneratedAssetsHaveTheSameShape()
    {
        DelveAssets generated = DelveAssets.Generate();
        Assert.Equal(DelveAtlas.Layers.Length, generated.Atlas.Layers);
        Assert.Equal(1, generated.Atlas.MipCount);
        Assert.SequenceEqual(DelveAssetSet.Build().Rgba, generated.Atlas.Pixels);
        AssertSounds(generated);
        Assert.Throws<ArgumentException>(() => generated.Sound("sounds/unknown"));
    }

    private static void AssertSounds(DelveAssets assets)
    {
        DelveSoundBank bank = DelveSoundBank.Build();
        for (int i = 0; i < bank.Count; i++)
        {
            PcmAudioData sound = assets.Sound(bank.Name(i));
            Assert.SequenceEqual(bank.Samples(i), sound.Samples);
            Assert.Equal(DelveSounds.SampleRate, sound.SampleRate);
            Assert.Equal(1, sound.Channels);
        }
    }
}
