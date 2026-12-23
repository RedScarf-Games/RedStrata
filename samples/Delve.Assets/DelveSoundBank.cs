using System;
using System.IO;
using RedStrata.Assets.Sounds;

namespace Delve.Assets;

/// <summary>All generated Delve sounds and music, in <see cref="DelveSounds.Names"/> order.</summary>
public sealed class DelveSoundBank
{
    private readonly short[][] _samples;

    private DelveSoundBank(short[][] samples) => _samples = samples;

    /// <summary>Number of sounds.</summary>
    public int Count => _samples.Length;

    /// <summary>Asset name of sound i (e.g. "sounds/dig_stone").</summary>
    public string Name(int i) => DelveSounds.Names[i];

    /// <summary>Mono 22050 Hz PCM16 samples of sound i.</summary>
    public short[] Samples(int i) => _samples[i];

    /// <summary>Synthesises every sound. Deterministic.</summary>
    public static DelveSoundBank Build()
    {
        var synth = new SoundSynth();
        var music = new MusicSynth(synth);
        var all = new short[DelveSounds.Names.Length][];
        for (int i = 0; i < all.Length; i++)
        {
            string name = DelveSounds.Names[i];
            all[i] = name.StartsWith("music/", StringComparison.Ordinal) ? music.Render(name) : synth.Render(name);
        }
        return new DelveSoundBank(all);
    }

    /// <summary>Writes each sound as "&lt;dir&gt;/&lt;name&gt;.wav", creating sounds/ and music/.</summary>
    public void WriteSounds(string dir)
    {
        ArgumentException.ThrowIfNullOrEmpty(dir);
        for (int i = 0; i < _samples.Length; i++)
        {
            string path = Path.Combine(dir, DelveSounds.Names[i].Replace('/', Path.DirectorySeparatorChar) + ".wav");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            Wav.Write(fs, _samples[i], 1, DelveSounds.SampleRate);
        }
    }
}
