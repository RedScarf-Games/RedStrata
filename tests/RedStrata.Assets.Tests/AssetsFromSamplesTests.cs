using System;
using System.IO;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Sounds;
using RedStrata.Core.Jobs;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

public class AssetsFromSamplesTests
{
    [Test]
    public void FromSamplesCopiesAndCountsFrames()
    {
        short[] samples = [1, 2, 3, 4, 5, 6];
        PcmAudioData audio = PcmAudioData.FromSamples(samples, 2, 22050);
        samples[0] = 99;
        Assert.Equal(2, audio.Channels);
        Assert.Equal(22050, audio.SampleRate);
        Assert.Equal(3, audio.FrameCount);
        Assert.SequenceEqual(new short[] { 1, 2, 3, 4, 5, 6 }, audio.Samples);
        Assert.Equal(0, PcmAudioData.FromSamples([], 1, 8000).FrameCount);
    }

    [Test]
    public void FromSamplesRejectsWhatWavRejects()
    {
        Assert.Throws<ArgumentNullException>(() => PcmAudioData.FromSamples(null!, 1, 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => PcmAudioData.FromSamples([], 0, 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => PcmAudioData.FromSamples([], 9, 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => PcmAudioData.FromSamples([], 1, 999));
        Assert.Throws<ArgumentOutOfRangeException>(() => PcmAudioData.FromSamples([], 1, 384001));
        Assert.Throws<ArgumentException>(() => PcmAudioData.FromSamples(new short[3], 2, 8000));
    }

    [Test]
    public void CookToPakWritesAndHonoursErrors()
    {
        string root = Path.Combine(Path.GetTempPath(), "rs-cooktopak-" + Guid.NewGuid().ToString("N"));
        try
        {
            string source = Path.Combine(root, "src");
            Directory.CreateDirectory(source);
            using (FileStream wav = File.Create(Path.Combine(source, "a.wav")))
            {
                Wav.Write(wav, new short[] { 1, -1 }, 1, 8000);
            }

            using var jobs = new JobScheduler(1, "test-cook");
            var cooker = new AssetCooker(ProcessorRegistry.CreateDefault(), PlatformProfile.Desktop, jobs, null);
            string pak = Path.Combine(root, "out", "a.rspak");
            Assert.Equal(0, cooker.CookToPak(source, pak).Failed);
            using (AssetPack pack = AssetPack.Open(pak))
            {
                Assert.Equal(2, pack.LoadSound("a.wav").FrameCount);
            }

            File.WriteAllBytes(Path.Combine(source, "bad.wav"), new byte[3]);
            string skipped = Path.Combine(root, "out", "skipped.rspak");
            Assert.Equal(1, cooker.CookToPak(source, skipped).Failed);
            Assert.False(File.Exists(skipped));
            Assert.Equal(1, cooker.CookToPak(source, skipped, writeOnErrors: true).Failed);
            using AssetPack partial = AssetPack.Open(skipped);
            Assert.True(partial.Contains("a.wav"));
            Assert.False(partial.Contains("bad.wav"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
