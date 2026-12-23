using System;
using RedStrata.Core.Determinism;

namespace Delve.Assets;

/// <summary>Oscillator shapes.</summary>
public enum Wave { Sine, Triangle, Square, Saw }

/// <summary>Deterministic per-sample noise source (Hash64 stream).</summary>
public struct NoiseGen
{
    private ulong _state;

    /// <summary>Creates a generator seeded from a name and salt.</summary>
    public NoiseGen(string name, int salt) => _state = Hash64.Mix(Hash64.Of(name), salt);

    /// <summary>Next value in [-1, 1).</summary>
    public double Next() => Hash64.ToSigned(Hash64.Next(ref _state));

    /// <summary>Next value in [0, 1).</summary>
    public double NextUnit() => Hash64.ToUnit(Hash64.Next(ref _state));
}

/// <summary>Sound-effect synthesiser: oscillators, filtered noise and envelopes, all in doubles.</summary>
public sealed class SoundSynth
{
    private const int TableSize = 2048;
    private const double TwoPi = 6.283185307179586;
    private readonly double[] _sine = new double[TableSize + 1];

    /// <summary>Builds the sine wavetable.</summary>
    public SoundSynth()
    {
        for (int i = 0; i <= TableSize; i++) _sine[i] = DetMath.Sin(TwoPi * i / TableSize);
    }

    /// <summary>Sine of a phase given in cycles (wavetable, linear interpolation).</summary>
    public double Sine(double cycles)
    {
        double p = (cycles - Math.Floor(cycles)) * TableSize;
        int i = (int)p;
        double f = p - i;
        return _sine[i] + (_sine[i + 1] - _sine[i]) * f;
    }

    /// <summary>Oscillator value for a phase in cycles.</summary>
    public double Osc(Wave w, double cycles)
    {
        double f = cycles - Math.Floor(cycles);
        switch (w)
        {
            case Wave.Sine: return Sine(cycles);
            case Wave.Triangle: return f < 0.5 ? 4.0 * f - 1.0 : 3.0 - 4.0 * f;
            case Wave.Square: return f < 0.5 ? 0.6 : -0.6;
            default: return 2.0 * f - 1.0;
        }
    }

    /// <summary>Envelope: linear attack then (1-x)^shape decay over the remaining time.</summary>
    public static double Envelope(double t, double dur, double attack, int shape)
    {
        if (t < 0 || t >= dur) return 0;
        double a = attack > 0 && t < attack ? t / attack : 1.0;
        double x = t / dur;
        double d = 1.0 - x;
        double e = d;
        for (int i = 1; i < shape; i++) e *= d;
        return a * e;
    }

    private static double OnePoleCoef(double hz)
    {
        double w = TwoPi * hz / DelveSounds.SampleRate;
        return w / (1.0 + w);
    }

    /// <summary>Adds a swept tone into the buffer.</summary>
    public void Tone(double[] b, double start, double dur, double f0, double f1, Wave w, double gain, double attack, int shape)
    {
        int s0 = (int)(start * DelveSounds.SampleRate);
        int n = (int)(dur * DelveSounds.SampleRate);
        double phase = 0;
        double inv = 1.0 / DelveSounds.SampleRate;
        for (int i = 0; i < n; i++)
        {
            int idx = s0 + i;
            if (idx >= b.Length) break;
            double t = i * inv;
            double freq = f0 + (f1 - f0) * (t / dur);
            phase += freq * inv;
            b[idx] += gain * Envelope(t, dur, attack, shape) * Osc(w, phase);
        }
    }

    /// <summary>Adds band-limited noise (low-pass at lowPassHz, high-pass at highPassHz if &gt; 0).</summary>
    public void NoiseBurst(double[] b, ref NoiseGen noise, double start, double dur, double lowPassHz, double highPassHz,
        double gain, double attack, int shape)
    {
        int s0 = (int)(start * DelveSounds.SampleRate);
        int n = (int)(dur * DelveSounds.SampleRate);
        double lpA = OnePoleCoef(lowPassHz);
        double hpA = highPassHz > 0 ? OnePoleCoef(highPassHz) : 0;
        double lp = 0, hp = 0;
        double inv = 1.0 / DelveSounds.SampleRate;
        for (int i = 0; i < n; i++)
        {
            int idx = s0 + i;
            if (idx >= b.Length) break;
            lp += lpA * (noise.Next() - lp);
            double v = lp;
            if (hpA > 0)
            {
                hp += hpA * (lp - hp);
                v = lp - hp;
            }
            // Filtering removes energy; compensate roughly so cutoffs keep similar loudness.
            b[idx] += gain * 2.5 * Envelope(i * inv, dur, attack, shape) * v;
        }
    }

    /// <summary>Renders a named sound effect as normalised PCM16.</summary>
    public short[] Render(string name)
    {
        double[] b = Design(name);
        return Finish(b, true);
    }

    /// <summary>Peak-normalises to 0.8 of full scale, optionally fades the tail, converts to PCM16.</summary>
    public static short[] Finish(double[] b, bool fadeTail)
    {
        if (fadeTail)
        {
            int fade = Math.Min(b.Length, DelveSounds.SampleRate / 100);
            for (int i = 0; i < fade; i++) b[b.Length - 1 - i] *= (double)i / fade;
        }
        double peak = 0;
        for (int i = 0; i < b.Length; i++)
        {
            double a = Math.Abs(b[i]);
            if (a > peak) peak = a;
        }
        double scale = peak > 1e-9 ? 0.8 * 32767.0 / peak : 0;
        var o = new short[b.Length];
        for (int i = 0; i < b.Length; i++) o[i] = (short)Math.Round(b[i] * scale);
        return o;
    }

    private static double[] Buf(double seconds) => new double[(int)(seconds * DelveSounds.SampleRate)];

    private double[] Design(string name)
    {
        var nz = new NoiseGen(name, 1);
        double[] b;
        switch (name)
        {
            case "sounds/dig_stone":
                b = Buf(0.16);
                NoiseBurst(b, ref nz, 0, 0.05, 7000, 1200, 1.0, 0, 2);
                Tone(b, 0, 0.02, 1800, 900, Wave.Square, 0.35, 0, 2);
                NoiseBurst(b, ref nz, 0.075, 0.07, 6000, 1500, 0.7, 0, 2);
                Tone(b, 0.075, 0.015, 2200, 1100, Wave.Square, 0.25, 0, 2);
                break;
            case "sounds/dig_dirt":
                b = Buf(0.2);
                NoiseBurst(b, ref nz, 0, 0.09, 1200, 80, 1.0, 0.004, 2);
                NoiseBurst(b, ref nz, 0.095, 0.09, 900, 80, 0.8, 0.004, 2);
                Tone(b, 0, 0.08, 110, 70, Wave.Sine, 0.4, 0.002, 2);
                break;
            case "sounds/dig_wood":
                b = Buf(0.22);
                Tone(b, 0, 0.14, 210, 160, Wave.Sine, 1.0, 0.001, 3);
                Tone(b, 0, 0.08, 420, 330, Wave.Triangle, 0.4, 0.001, 3);
                NoiseBurst(b, ref nz, 0, 0.03, 2500, 300, 0.5, 0, 2);
                Tone(b, 0.1, 0.1, 190, 150, Wave.Sine, 0.7, 0.001, 3);
                NoiseBurst(b, ref nz, 0.1, 0.025, 2200, 300, 0.35, 0, 2);
                break;
            case "sounds/dig_leaves":
                b = Buf(0.25);
                for (int k = 0; k < 6; k++)
                    NoiseBurst(b, ref nz, k * 0.035 + nz.NextUnit() * 0.01, 0.045, 9000, 3000, 0.6 + 0.3 * nz.NextUnit(), 0.006, 1);
                break;
            case "sounds/break_stone":
                b = Buf(0.45);
                Tone(b, 0, 0.18, 130, 50, Wave.Sine, 0.8, 0.002, 2);
                for (int k = 0; k < 7; k++)
                {
                    double t = k * 0.04 + nz.NextUnit() * 0.02;
                    NoiseBurst(b, ref nz, t, 0.06, 6500, 1000, 0.9 - k * 0.08, 0, 2);
                    Tone(b, t, 0.015, 1400 + 900 * nz.NextUnit(), 700, Wave.Square, 0.25, 0, 2);
                }
                NoiseBurst(b, ref nz, 0.05, 0.3, 2500, 200, 0.5, 0.01, 2);
                break;
            case "sounds/break_dirt":
                b = Buf(0.4);
                Tone(b, 0, 0.2, 90, 45, Wave.Sine, 0.9, 0.003, 2);
                NoiseBurst(b, ref nz, 0, 0.3, 1400, 80, 1.0, 0.006, 2);
                NoiseBurst(b, ref nz, 0.12, 0.2, 1000, 80, 0.7, 0.006, 2);
                break;
            case "sounds/break_wood":
                b = Buf(0.5);
                Tone(b, 0, 0.25, 240, 120, Wave.Sine, 1.0, 0.001, 3);
                Tone(b, 0, 0.12, 520, 300, Wave.Triangle, 0.4, 0.001, 3);
                for (int k = 0; k < 4; k++)
                {
                    double t = k * 0.05 + nz.NextUnit() * 0.02;
                    NoiseBurst(b, ref nz, t, 0.05, 3500, 400, 0.7, 0, 2);
                    Tone(b, t, 0.1, 300 + 150 * nz.NextUnit(), 180, Wave.Sine, 0.4, 0.001, 3);
                }
                break;
            case "sounds/place":
                b = Buf(0.16);
                Tone(b, 0, 0.12, 150, 70, Wave.Sine, 1.0, 0.002, 2);
                NoiseBurst(b, ref nz, 0, 0.06, 1500, 100, 0.5, 0.002, 2);
                break;
            case "sounds/step_stone":
                b = Buf(0.12);
                NoiseBurst(b, ref nz, 0, 0.09, 3200, 300, 0.8, 0.002, 2);
                Tone(b, 0, 0.07, 130, 80, Wave.Sine, 0.6, 0.002, 2);
                break;
            case "sounds/step_grass":
                b = Buf(0.14);
                NoiseBurst(b, ref nz, 0, 0.12, 3500, 900, 0.8, 0.02, 2);
                Tone(b, 0, 0.06, 100, 70, Wave.Sine, 0.3, 0.004, 2);
                break;
            case "sounds/hurt":
                b = Buf(0.35);
                Tone(b, 0, 0.3, 360, 150, Wave.Saw, 0.5, 0.004, 2);
                Tone(b, 0, 0.3, 366, 153, Wave.Square, 0.3, 0.004, 2);
                NoiseBurst(b, ref nz, 0, 0.08, 3000, 300, 0.4, 0, 2);
                break;
            case "sounds/death":
                b = Buf(1.0);
                Tone(b, 0, 0.95, 330, 55, Wave.Saw, 0.5, 0.01, 2);
                Tone(b, 0, 0.95, 336, 58, Wave.Triangle, 0.6, 0.01, 2);
                NoiseBurst(b, ref nz, 0, 0.15, 2500, 200, 0.4, 0, 2);
                break;
            case "sounds/eat":
                b = Buf(0.42);
                for (int k = 0; k < 3; k++)
                {
                    double t = k * 0.12;
                    NoiseBurst(b, ref nz, t, 0.09, 1900, 250, 1.0 - k * 0.15, 0.004, 2);
                    Tone(b, t, 0.07, 190 - 20 * k, 110, Wave.Sine, 0.5, 0.002, 2);
                }
                break;
            case "sounds/pickup":
                b = Buf(0.22);
                Tone(b, 0, 0.09, 988, 1000, Wave.Sine, 0.8, 0.003, 2);
                Tone(b, 0.07, 0.15, 1318, 1330, Wave.Sine, 0.9, 0.003, 2);
                Tone(b, 0.07, 0.15, 2636, 2660, Wave.Sine, 0.12, 0.003, 3);
                break;
            case "sounds/craft":
                b = Buf(0.5);
                double[] notes = [523.25, 659.25, 783.99];
                for (int k = 0; k < 3; k++)
                {
                    Tone(b, k * 0.1, 0.2, notes[k], notes[k], Wave.Triangle, 0.7, 0.003, 2);
                    Tone(b, k * 0.1, 0.2, notes[k] * 2, notes[k] * 2, Wave.Sine, 0.2, 0.003, 3);
                }
                NoiseBurst(b, ref nz, 0, 0.03, 5000, 1500, 0.3, 0, 2);
                break;
            case "sounds/furnace_lit":
                b = Buf(0.8);
                Tone(b, 0, 0.5, 60, 90, Wave.Sine, 0.8, 0.12, 2);
                NoiseBurst(b, ref nz, 0, 0.7, 1800, 150, 1.0, 0.25, 2);
                for (int k = 0; k < 8; k++)
                    NoiseBurst(b, ref nz, 0.15 + nz.NextUnit() * 0.5, 0.01, 8000, 2000, 0.5, 0, 1);
                break;
            case "sounds/swing":
                b = Buf(0.3);
                NoiseBurst(b, ref nz, 0, 0.28, 2800, 500, 1.0, 0.1, 2);
                break;
            case "sounds/hit":
                b = Buf(0.2);
                Tone(b, 0, 0.15, 170, 45, Wave.Sine, 1.0, 0.001, 2);
                NoiseBurst(b, ref nz, 0, 0.05, 4000, 400, 0.8, 0, 2);
                Tone(b, 0, 0.03, 900, 400, Wave.Square, 0.2, 0, 2);
                break;
            case "sounds/mob_growl":
                b = Buf(1.0);
                for (int k = 0; k < 6; k++)
                {
                    double t = k * 0.13;
                    Tone(b, t, 0.16, 72, 58, Wave.Saw, 0.5, 0.02, 1);
                    Tone(b, t, 0.16, 76, 60, Wave.Saw, 0.5, 0.02, 1);
                    Tone(b, t, 0.16, 144, 118, Wave.Square, 0.15, 0.02, 1);
                }
                NoiseBurst(b, ref nz, 0, 0.9, 700, 80, 0.5, 0.1, 1);
                break;
            case "sounds/mob_hurt":
                b = Buf(0.4);
                Tone(b, 0, 0.35, 220, 110, Wave.Saw, 0.5, 0.005, 2);
                Tone(b, 0, 0.35, 227, 113, Wave.Saw, 0.5, 0.005, 2);
                NoiseBurst(b, ref nz, 0, 0.3, 900, 100, 0.5, 0.005, 2);
                break;
            case "sounds/mob_death":
                b = Buf(1.2);
                Tone(b, 0, 1.1, 170, 38, Wave.Saw, 0.5, 0.01, 2);
                Tone(b, 0, 1.1, 176, 40, Wave.Saw, 0.5, 0.01, 2);
                Tone(b, 0, 1.1, 85, 20, Wave.Square, 0.25, 0.01, 2);
                NoiseBurst(b, ref nz, 0, 0.9, 800, 80, 0.5, 0.02, 2);
                break;
            case "sounds/critter_chirp":
                b = Buf(0.35);
                for (int k = 0; k < 3; k++)
                {
                    double t = k * 0.1;
                    Tone(b, t, 0.07, 2800 + 150 * k, 4100 + 150 * k, Wave.Sine, 0.9, 0.006, 1);
                    Tone(b, t, 0.07, 5600 + 300 * k, 8200 + 300 * k, Wave.Sine, 0.08, 0.006, 1);
                }
                break;
            case "sounds/splash":
                b = Buf(0.7);
                NoiseBurst(b, ref nz, 0, 0.6, 4500, 300, 1.0, 0.03, 2);
                for (int k = 0; k < 6; k++)
                {
                    double f = 350 + 500 * nz.NextUnit();
                    Tone(b, 0.05 + k * 0.07 + nz.NextUnit() * 0.03, 0.08, f, f * 2, Wave.Sine, 0.3, 0.004, 2);
                }
                break;
            case "sounds/lava_bubble":
                b = Buf(0.9);
                NoiseBurst(b, ref nz, 0, 0.9, 350, 40, 0.8, 0.1, 1);
                for (int k = 0; k < 7; k++)
                {
                    double f = 90 + 120 * nz.NextUnit();
                    Tone(b, k * 0.11 + nz.NextUnit() * 0.04, 0.11, f, f * 2.4, Wave.Sine, 0.7, 0.01, 2);
                }
                break;
            case "sounds/click":
                b = Buf(0.06);
                Tone(b, 0, 0.025, 1500, 900, Wave.Square, 0.6, 0, 2);
                Tone(b, 0, 0.05, 700, 500, Wave.Triangle, 0.5, 0.001, 2);
                break;
            case "sounds/win":
                b = Buf(1.2);
                double[] arp = [523.25, 659.25, 783.99, 1046.5, 1318.5];
                for (int k = 0; k < 5; k++)
                {
                    bool last = k == 4;
                    double dur = last ? 0.65 : 0.3;
                    Tone(b, k * 0.14, dur, arp[k], arp[k], Wave.Triangle, 0.7, 0.004, 2);
                    Tone(b, k * 0.14, dur, arp[k] * 2, arp[k] * 2, Wave.Sine, 0.15, 0.004, 2);
                }
                Tone(b, 0.56, 0.6, 523.25, 523.25, Wave.Sine, 0.4, 0.01, 2);
                Tone(b, 0.56, 0.6, 783.99, 783.99, Wave.Sine, 0.3, 0.01, 2);
                break;
            default:
                throw new ArgumentException("Unknown sound: " + name, nameof(name));
        }
        return b;
    }
}
