using System;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Audio;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Audio.Tests;

public sealed class MixerTests
{
    private static readonly AudioFormat Fmt = new AudioFormat(44100, 2);

    private static AudioClip Constant(short value, int frames, int channels = 1, int rate = 44100)
    {
        var s = new short[frames * channels];
        Array.Fill(s, value);
        return new AudioClip(s, channels, rate);
    }

    private static PlayParams P(AudioBus bus = AudioBus.Sfx, bool loop = false, float pan = 0f)
        => new PlayParams(1f, 1f, pan, bus, loop);

    [Test]
    public void ClipValidation()
    {
        Assert.True(Throws(() => new AudioClip(new short[3], 2, 44100)));
        Assert.True(Throws(() => new AudioClip(new short[4], 3, 44100)));
        Assert.True(Throws(() => new AudioClip(new short[4], 1, 100)));
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; } catch (ArgumentException) { return true; }
    }

    private static bool AllZero(short[] b)
    {
        for (int i = 0; i < b.Length; i++) if (b[i] != 0) return false;
        return true;
    }

    [Test]
    public void PlayRejectsInvalidBusAndEmptyClip()
    {
        var m = new AudioMixer(Fmt);
        Assert.Equal(-1, m.Play(Constant(1000, 100), new PlayParams(1f, 1f, 0f, (AudioBus)200, false)));
        Assert.Equal(-1, m.Play(Constant(1000, 100), new PlayParams(1f, 1f, 0f, AudioBus.Count, false)));
        try
        {
            var empty = new AudioClip(Array.Empty<short>(), 1, 44100);
            Assert.Equal(-1, m.Play(empty, P()));
        }
        catch (ArgumentException)
        {
            // Empty clips cannot even be constructed; nothing more to check.
        }

        int h = m.Play(Constant(4000, 1000), new PlayParams(float.NaN, float.PositiveInfinity, float.NaN, AudioBus.Sfx, false));
        Assert.True(h > 0);
        var buf = new short[200];
        m.Render(buf);
        Assert.True(buf[100] != 0 || buf[101] != 0);
    }

    [Test]
    public void StopSurvivesFullRing()
    {
        var m = new AudioMixer(Fmt, 32, 64);
        int loop = m.Play(Constant(5000, 500), P(loop: true));
        var buf = new short[200];
        m.Render(buf);
        Assert.True(buf[100] != 0);
        while (m.Play(Constant(0, 10), P()) > 0) { }
        m.Stop(loop);
        m.Render(buf);
        m.Render(buf);
        Assert.True(AllZero(buf));
    }

    [Test]
    public void StopOverflowIsKeptPending()
    {
        var m = new AudioMixer(Fmt, 32, 8);
        int a = m.Play(Constant(5000, 500), P(loop: true));
        int b = m.Play(Constant(5000, 500), P(loop: true));
        int c = m.Play(Constant(5000, 500), P(loop: true));
        while (m.Play(Constant(0, 10), P()) > 0) { }
        m.Stop(a);
        m.Stop(b);
        m.Stop(c); // ring is full: held in the pending list
        var buf = new short[200];
        m.Render(buf);
        m.SetBusVolume(AudioBus.Sfx, 1f); // flushes the pending stop
        m.Render(buf);
        m.Render(buf);
        Assert.True(AllZero(buf));
    }

    [Test]
    public void TwoVoicesSum()
    {
        var m = new AudioMixer(Fmt);
        m.Play(Constant(4000, 1000), P(pan: -1f));
        var buf = new short[200];
        m.Render(buf);
        Assert.Near(4000, buf[100], 2);
        m.Play(Constant(6000, 1000), P(pan: -1f));
        m.Render(buf);
        Assert.Near(10000, buf[100], 3);
        Assert.Equal((short)0, buf[101]);
    }

    [Test]
    public void ClampsAtFullScale()
    {
        var m = new AudioMixer(Fmt);
        m.Play(Constant(30000, 1000), P(pan: -1f));
        m.Play(Constant(30000, 1000), P(pan: -1f));
        var buf = new short[200];
        m.Render(buf);
        Assert.Equal((short)32767, buf[50]);
    }

    [Test]
    public void LoopedKeepsPlaying()
    {
        var m = new AudioMixer(Fmt);
        m.Play(Constant(5000, 10), P(loop: true, pan: -1f));
        var buf = new short[2000];
        m.Render(buf);
        Assert.Near(5000, buf[1998], 2);
    }

    [Test]
    public void NonLoopedEndsAndFrees()
    {
        var m = new AudioMixer(Fmt, 1);
        m.Play(Constant(5000, 10), P(pan: -1f));
        var buf = new short[100];
        m.Render(buf);
        Assert.Near(5000, buf[0], 2);
        Assert.Equal((short)0, buf[40]);
        // The single voice is free again.
        Assert.True(m.Play(Constant(1000, 10), P()) >= 0);
    }

    [Test]
    public void StaleHandleDoesNotStopReusedVoice()
    {
        var m = new AudioMixer(Fmt, 1);
        int h1 = m.Play(Constant(5000, 10), P(pan: -1f));
        m.Render(new short[100]);
        int h2 = m.Play(Constant(7000, 1000), P(pan: -1f));
        Assert.True(h2 >= 0 && h2 != h1);
        m.Stop(h1);
        var buf = new short[100];
        m.Render(buf);
        Assert.Near(7000, buf[50], 2);
        m.Stop(h2);
        m.Render(buf);
        Assert.Equal((short)0, buf[50]);
    }

    [Test]
    public void ResamplingHalvesSpeed()
    {
        var m = new AudioMixer(Fmt);
        m.Play(Constant(5000, 100, 1, 22050), P(pan: -1f));
        var buf = new short[2 * 300];
        m.Render(buf);
        int lastNonZero = -1;
        for (int f = 0; f < 300; f++) if (buf[f * 2] != 0) lastNonZero = f;
        Assert.InRange(lastNonZero, 197, 200);
    }

    [Test]
    public void BusVolumeZeroSilencesMusicNotSfx()
    {
        var m = new AudioMixer(Fmt);
        m.SetBusVolume(AudioBus.Music, 0f);
        m.Play(Constant(5000, 1000), P(AudioBus.Music, pan: -1f));
        var buf = new short[100];
        m.Render(buf);
        Assert.Equal((short)0, buf[20]);
        m.Play(Constant(5000, 1000), P(AudioBus.Sfx, pan: -1f));
        m.Render(buf);
        Assert.Near(5000, buf[20], 2);
    }

    [Test]
    public void PanLeftPutsEnergyLeft()
    {
        var m = new AudioMixer(Fmt);
        m.Play(Constant(5000, 100), P(pan: -1f));
        var buf = new short[100];
        m.Render(buf);
        Assert.True(buf[10] > 4000);
        Assert.True(Math.Abs(buf[11]) < 10);
    }

    [Test]
    public void ConcurrentCommandsDoNotCrashOrLoseStop()
    {
        var m = new AudioMixer(Fmt, 16, 64);
        int lastLoop = -1;
        bool stopDone = false;
        var clip = Constant(1000, 50);
        var loopClip = Constant(1000, 50);
        var task = Task.Run(() =>
        {
            var end = Environment.TickCount64 + 200;
            while (Environment.TickCount64 < end)
            {
                m.Play(clip, P());
                m.SetBusVolume(AudioBus.Sfx, 0.5f);
            }
            lastLoop = m.Play(loopClip, P(AudioBus.Music, true));
            m.Stop(lastLoop);
            Volatile.Write(ref stopDone, true);
        });
        var buf = new short[512];
        while (!Volatile.Read(ref stopDone)) m.Render(buf);
        task.Wait();
        m.Render(buf);
        m.Render(buf);
        // Looping music voice was stopped: nothing left of it (finite sfx clips are done too).
        for (int i = 0; i < 20; i++) m.Render(buf);
        for (int i = 0; i < buf.Length; i++) Assert.Equal((short)0, buf[i]);
    }

    [Test]
    public void RenderAllocatesNothing()
    {
        var m = new AudioMixer(Fmt);
        m.Play(Constant(3000, 500), P(loop: true));
        var buf = new short[1024];
        using NoGcScope noGc = NoGcScope.Enter();
        m.Render(buf);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) m.Render(buf);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
    }

    [Test]
    public void AttenuatePanRightOfListener()
    {
        // Yaw 0 faces +Z, screen-right is -X.
        AudioSpatial.Attenuate(new Double3(0, 0, 0), 0.0, new Double3(-5, 0, 0), 10, out float vol, out float pan);
        Assert.True(pan > 0.9f);
        Assert.Near(0.25, vol, 0.001);
        AudioSpatial.Attenuate(new Double3(0, 0, 0), 0.0, new Double3(5, 0, 0), 10, out _, out pan);
        Assert.True(pan < -0.9f);
        AudioSpatial.Attenuate(new Double3(0, 0, 0), 0.0, new Double3(0, 0, 20), 10, out vol, out _);
        Assert.Equal(0f, vol);
    }
}
