using System;
using RedStrata.Core.Determinism;

namespace Delve.Assets;

/// <summary>Generates the calm ambient loops. Every note wraps around the buffer end, so loops are seamless.</summary>
public sealed class MusicSynth
{
    private static readonly int[] MajorPentatonic = [0, 2, 4, 7, 9];
    private static readonly int[] Dorian = [0, 2, 3, 5, 7, 9, 10];
    private readonly SoundSynth _synth;

    /// <summary>Creates a music synthesiser sharing the wavetable of a sound synthesiser.</summary>
    public MusicSynth(SoundSynth synth) => _synth = synth;

    /// <summary>Renders "music/ambient_1", "music/ambient_2" or "music/cave" as normalised PCM16.</summary>
    public short[] Render(string name)
    {
        ulong seed = Hash64.Of(name);
        double[] dry;
        switch (name)
        {
            case "music/ambient_1": dry = Ambient(seed, 48.0, 8.0, 261.63 / 2, MajorPentatonic, 0.5, 0.55); break;
            case "music/ambient_2": dry = Ambient(seed, 56.0, 14.0, 220.0 / 2, Dorian, 0.3, 0.45); break;
            case "music/cave": dry = Cave(seed, 44.0); break;
            default: throw new ArgumentException("Unknown music: " + name, nameof(name));
        }
        return SoundSynth.Finish(dry, false);
    }

    private static double Freq(double root, int semitones) => root * DetMath.Pow(2.0, semitones / 12.0);

    private static int Wrap(int i, int n) => i >= n ? i - n * (i / n) : i;

    /// <summary>Soft pad note: smooth attack and release, slight detune, wrapped around the buffer.</summary>
    private void Pad(double[] b, double start, double dur, double freq, double gain)
    {
        int n = (int)(dur * DelveSounds.SampleRate);
        int s0 = (int)(start * DelveSounds.SampleRate);
        double inv = 1.0 / DelveSounds.SampleRate;
        double ph1 = 0, ph2 = 0, ph3 = 0;
        double f2 = freq * 1.004, f3 = freq * 2.0;
        double fade = Math.Min(dur * 0.4, 3.0);
        for (int i = 0; i < n; i++)
        {
            double t = i * inv;
            double e = 1.0;
            if (t < fade) { double x = t / fade; e = x * x * (3 - 2 * x); }
            else if (t > dur - fade) { double x = (dur - t) / fade; e = x * x * (3 - 2 * x); }
            ph1 += freq * inv; ph2 += f2 * inv; ph3 += f3 * inv;
            double v = _synth.Sine(ph1) + 0.8 * _synth.Sine(ph2) + 0.2 * _synth.Osc(Wave.Triangle, ph3);
            b[Wrap(s0 + i, b.Length)] += gain * e * v;
        }
    }

    /// <summary>Plucked note: fast attack, long quadratic decay, with a soft second harmonic.</summary>
    private void Pluck(double[] b, double start, double dur, double freq, double gain, double inharmonic)
    {
        int n = (int)(dur * DelveSounds.SampleRate);
        int s0 = (int)(start * DelveSounds.SampleRate);
        double inv = 1.0 / DelveSounds.SampleRate;
        double ph1 = 0, ph2 = 0, ph3 = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i * inv;
            double e = SoundSynth.Envelope(t, dur, 0.008, 3);
            ph1 += freq * inv; ph2 += freq * 2.0 * inv; ph3 += freq * inharmonic * inv;
            double v = _synth.Sine(ph1) + 0.3 * e * _synth.Sine(ph2) + 0.12 * e * _synth.Sine(ph3);
            b[Wrap(s0 + i, b.Length)] += gain * e * v;
        }
    }

    private static void Echo(double[] dry, double delaySec, double g1, double g2, double g3)
    {
        int n = dry.Length;
        int d = (int)(delaySec * DelveSounds.SampleRate);
        var wet = new double[n];
        for (int i = 0; i < n; i++)
        {
            wet[i] = dry[i]
                + g1 * dry[((i - d) % n + n) % n]
                + g2 * dry[((i - 2 * d) % n + n) % n]
                + g3 * dry[((i - 3 * d) % n + n) % n];
        }
        Array.Copy(wet, dry, n);
    }

    /// <summary>Circular two-pass low-pass so the loop seam stays smooth.</summary>
    private static void CircularLowPass(double[] b, double hz)
    {
        double w = 6.283185307179586 * hz / DelveSounds.SampleRate;
        double a = w / (1.0 + w);
        double y = b[b.Length - 1];
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < b.Length; i++)
            {
                y += a * (b[i] - y);
                if (pass == 1) b[i] = y;
            }
    }

    private double[] Ambient(ulong seed, double seconds, double bar, double root, int[] scale, double pluckDensity, double pluckGain)
    {
        var b = new double[(int)(seconds * DelveSounds.SampleRate)];
        int bars = (int)(seconds / bar);
        double barLen = seconds / bars;
        for (int k = 0; k < bars; k++)
        {
            ulong h = Hash64.Mix(seed, k);
            int r = Hash64.Below(h, scale.Length);
            // Chord: scale degrees r, r+2, r+4 (stacked thirds within the scale), pad long enough to overlap.
            for (int c = 0; c < 3; c++)
            {
                int deg = r + c * 2;
                int semi = scale[deg % scale.Length] + 12 * (deg / scale.Length);
                Pad(b, k * barLen, barLen + 4.0, Freq(root, semi), 0.35);
            }
        }
        double step = barLen / 8.0;
        int steps = (int)(seconds / step);
        for (int s = 0; s < steps; s++)
        {
            ulong h = Hash64.Mix(seed ^ 0x9E3779B97F4A7C15UL, s);
            if (Hash64.ToUnit(h) > pluckDensity) continue;
            ulong h2 = Hash64.Finalize(h);
            int deg = Hash64.Below(h2, scale.Length * 2 - 1);
            int semi = scale[deg % scale.Length] + 12 * (deg / scale.Length) + 12;
            Pluck(b, s * step, 2.2, Freq(root, semi), pluckGain * (0.6 + 0.4 * Hash64.ToUnit(h2)), 2.76);
        }
        Echo(b, step * 3.0, 0.45, 0.25, 0.12);
        CircularLowPass(b, 3500);
        return b;
    }

    private double[] Cave(ulong seed, double seconds)
    {
        int n = (int)(seconds * DelveSounds.SampleRate);
        var b = new double[n];
        double inv = 1.0 / DelveSounds.SampleRate;
        double[] drones = [55.0, 82.41, 110.0, 41.2];
        for (int d = 0; d < drones.Length; d++)
        {
            // LFO cycle counts are integers over the loop, so modulation is seamless.
            int lfoCycles = 2 + d + (int)Hash64.Below(Hash64.Mix(seed, 100 + d), 3);
            double ph = 0;
            double f = drones[d];
            // Pick the frequency so an integer number of cycles fits in the loop.
            double cycles = Math.Round(f * seconds);
            f = cycles / seconds;
            double gain = d == 3 ? 0.9 : 0.6;
            for (int i = 0; i < n; i++)
            {
                ph = f * i * inv;
                double lfo = 0.6 + 0.4 * _synth.Sine(lfoCycles * (double)i / n + d * 0.23);
                b[i] += gain * lfo * (_synth.Sine(ph) + 0.25 * _synth.Sine(ph * 2.0 + 0.1));
            }
        }
        var nz = new NoiseGen("music/cave", 7);
        double lp = 0;
        double a = 0.04;
        for (int i = 0; i < n; i++)
        {
            lp += a * (nz.Next() - lp);
            double lfo = 0.5 + 0.5 * _synth.Sine(3.0 * i / n);
            b[i] += 1.6 * lfo * lp;
        }
        double[] scale = [0, 3, 5, 7, 10];
        for (int s = 0; s < 8; s++)
        {
            ulong h = Hash64.Mix(seed, 500 + s);
            double t = s * (seconds / 8.0) + 1.0 + 3.0 * Hash64.ToUnit(h);
            int semi = (int)scale[Hash64.Below(Hash64.Finalize(h), scale.Length)] + 12 * (1 + Hash64.Below(h >> 7, 2));
            Pluck(b, t, 4.5, Freq(110.0, semi), 0.5, 2.76);
        }
        Echo(b, 0.62, 0.55, 0.35, 0.2);
        CircularLowPass(b, 1800);
        return b;
    }
}
