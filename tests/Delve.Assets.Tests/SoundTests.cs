using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Delve.Assets;
using Delve.Game;
using RedStrata.Testing;

namespace Delve.Assets.Tests;

public class SoundTests
{
    private static DelveSoundBank? _bank;
    private static DelveSoundBank Bank => _bank ??= DelveSoundBank.Build();

    [Test]
    public void EveryGameSoundHasAName()
    {
        var names = new HashSet<string>(DelveSounds.Names);
        foreach (GameSound s in Enum.GetValues<GameSound>())
        {
            if (s == GameSound.None || s == GameSound.Count) continue;
            Assert.True(names.Contains(DelveSounds.ForGameSound(s.ToString())), "missing " + s);
        }
        Assert.Equal(26 + 3, DelveSounds.Names.Length);
        Assert.Equal("sounds/dig_stone", DelveSounds.ForGameSound("DigStone"));
        Assert.Equal("sounds/win", DelveSounds.ForGameSound("Win"));
    }

    [Test]
    public void BuildIsDeterministic()
    {
        var sw = Stopwatch.StartNew();
        var a = DelveSoundBank.Build();
        Console.WriteLine($"Build() took {sw.ElapsedMilliseconds} ms");
        var b = DelveSoundBank.Build();
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++)
            Assert.True(a.Samples(i).AsSpan().SequenceEqual(b.Samples(i)), "differs: " + a.Name(i));
    }

    [Test]
    public void LengthsAndLevelsAreSane()
    {
        for (int i = 0; i < Bank.Count; i++)
        {
            short[] s = Bank.Samples(i);
            string name = Bank.Name(i);
            double sec = (double)s.Length / DelveSounds.SampleRate;
            if (name.StartsWith("music/", StringComparison.Ordinal)) Assert.InRange(sec, 40, 60, name);
            else Assert.InRange(sec, 0.03, 1.5, name);
            int peak = 0;
            foreach (short v in s) peak = Math.Max(peak, Math.Abs((int)v));
            Assert.True(peak <= 0.9 * 32767 && peak > 0.2 * 32767, $"{name} peak {peak}");
        }
    }

    [Test]
    public void MusicLoopsSeamlessly()
    {
        for (int i = 0; i < Bank.Count; i++)
        {
            if (!Bank.Name(i).StartsWith("music/", StringComparison.Ordinal)) continue;
            short[] s = Bank.Samples(i);
            Assert.True(Math.Abs(s[^1] - s[0]) < 2000, Bank.Name(i) + " seam " + (s[^1] - s[0]));
        }
    }

    [Test]
    public void WriteToEnvDirIfRequested()
    {
        string? dir = Environment.GetEnvironmentVariable("DELVE_SOUND_OUT");
        if (!string.IsNullOrEmpty(dir)) Bank.WriteSounds(dir);
    }

    [Test]
    public void WavFilesAreValid()
    {
        string dir = Path.Combine(Path.GetTempPath(), "delve-sound-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Bank.WriteSounds(dir);
            for (int i = 0; i < Bank.Count; i++)
            {
                byte[] d = File.ReadAllBytes(Path.Combine(dir, Bank.Name(i).Replace('/', Path.DirectorySeparatorChar) + ".wav"));
                int dataLen = Bank.Samples(i).Length * 2;
                Assert.Equal(44 + dataLen, d.Length);
                Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(d, 0, 4));
                Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(d, 8, 4));
                Assert.Equal("data", System.Text.Encoding.ASCII.GetString(d, 36, 4));
                Assert.Equal(36 + dataLen, BitConverter.ToInt32(d, 4));
                Assert.Equal(dataLen, BitConverter.ToInt32(d, 40));
                Assert.Equal(DelveSounds.SampleRate, BitConverter.ToInt32(d, 24));
                Assert.Equal((short)1, BitConverter.ToInt16(d, 22));
                Assert.Equal((short)16, BitConverter.ToInt16(d, 34));
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
