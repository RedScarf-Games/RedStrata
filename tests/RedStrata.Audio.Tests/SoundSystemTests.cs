using System;
using System.Collections.Generic;
using RedStrata.Audio;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.Audio.Tests;

public sealed class SoundSystemTests
{
    /// <summary>A device that renders only when the test asks.</summary>
    private sealed class FakeOutput(AudioFormat format) : IAudioOutput
    {
        private IAudioRenderCallback? _callback;
        public AudioFormat Format { get; } = format;
        public bool IsRunning { get; private set; }
        public bool FailStart { get; init; }
        public int Stops { get; private set; }
        public bool Disposed { get; private set; }

        public void Start(IAudioRenderCallback callback)
        {
            if (FailStart) throw new InvalidOperationException("start");
            _callback = callback;
            IsRunning = true;
        }

        public void Stop()
        {
            Stops++;
            IsRunning = false;
        }

        public void Dispose() => Disposed = true;

        public void Render(short[] buffer) => _callback!.Render(buffer);

        /// <summary>The left sample at the end of a fresh block.</summary>
        public int Level()
        {
            var buffer = new short[200];
            Render(buffer);
            return buffer[198];
        }
    }

    private sealed class Warnings : ILogSink
    {
        public List<string> Lines { get; } = [];
        public void Write(LogLevel level, string category, string message, Exception? error)
        {
            if (level >= LogLevel.Warning) Lines.Add(message);
        }
    }

    private static readonly AudioFormat Fmt = new(44100, 2);
    private const double Center = 0.70710678; // gain of a centred mono clip on each side

    private static AudioClip Constant(short value, int frames = 100)
    {
        var samples = new short[frames];
        Array.Fill(samples, value);
        return new AudioClip(samples, 1, 44100);
    }

    private static (SoundSystem, FakeOutput) Make()
    {
        var output = new FakeOutput(Fmt);
        return (new SoundSystem(_ => output, Logger.None), output);
    }

    private static void CheckSilent(Func<AudioFormat, IAudioOutput?>? factory)
    {
        var log = new Warnings();
        using var sounds = new SoundSystem(factory, new Logger(log, "audio"));
        AudioClip clip = Constant(1000);
        Assert.True(sounds.IsSilent);
        Assert.Equal(-1, sounds.Play(clip, AudioBus.Sfx));
        Assert.Equal(-1, sounds.PlayAt(clip, Double3.Zero, AudioBus.Sfx));
        sounds.SetVoice(-1, 1);
        sounds.Stop(-1);
        sounds.SetVolume(AudioBus.Master, 0.5f);
        sounds.SetListener(Double3.Zero, 0);
        sounds.Paused = true;
        sounds.Music.Want(clip);
        for (int i = 0; i < 10; i++) sounds.Update(1);
        Assert.Equal(1, log.Lines.Count);
    }

    [Test]
    public void MissingDeviceIsSilentWithOneWarning()
    {
        CheckSilent(null);
        CheckSilent(_ => null);
        CheckSilent(_ => throw new InvalidOperationException("no device"));
    }

    [Test]
    public void UnusableDeviceIsClosedAndSilent()
    {
        var failing = new FakeOutput(Fmt) { FailStart = true };
        CheckSilent(_ => failing);
        Assert.True(failing.Disposed);
        var surround = new FakeOutput(new AudioFormat(44100, 6));
        CheckSilent(_ => surround);
        Assert.True(surround.Disposed);
    }

    [Test]
    public void VoiceCountIsChecked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new SoundSystem(null, Logger.None, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new SoundSystem(null, Logger.None, 256));
    }

    [Test]
    public void DisposeStopsTheDevice()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        Assert.False(sounds.IsSilent);
        sounds.Dispose();
        sounds.Dispose();
        Assert.Equal(1, output.Stops);
        Assert.True(output.Disposed);
        Assert.Equal(-1, sounds.Play(Constant(1000), AudioBus.Sfx));
    }

    [Test]
    public void PausedRendersSilenceAndKeepsTheDeviceRunning()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        sounds.Play(Constant(10000), AudioBus.Ambience, loop: true);
        Assert.Near(10000 * Center, output.Level(), 3);
        sounds.Paused = true;
        Assert.True(sounds.Paused);
        Assert.Equal(-1, sounds.Play(Constant(10000), AudioBus.Sfx));
        Assert.Equal(0, output.Level());
        Assert.True(output.IsRunning);
        Assert.Equal(0, output.Stops);
        sounds.Paused = false;
        Assert.Near(10000 * Center, output.Level(), 3);
    }

    [Test]
    public void SetVoiceWhilePausedIsAppliedOnResume()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        sounds.Paused = true;
        int voice = sounds.Play(Constant(10000), AudioBus.Sfx, loop: true);
        sounds.SetVoice(voice, 0.5f);
        Assert.Equal(0, output.Level());
        sounds.Paused = false;
        output.Level();
        Assert.Near(5000 * Center, output.Level(), 3);
    }

    [Test]
    public void SetVoiceRampsOverOneBlock()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        int voice = sounds.Play(Constant(20000), AudioBus.Sfx, loop: true);
        var buffer = new short[2 * 512];
        output.Render(buffer);
        int full = buffer[^2];
        foreach ((float volume, float pan, double left) in new[] { (0f, 0f, 0.0), (1f, -1f, 20000.0), (0.5f, 0f, 10000 * Center) })
        {
            int previousLeft = buffer[^2];
            int previousRight = buffer[^1];
            sounds.SetVoice(voice, volume, pan);
            output.Render(buffer);
            int allowed = (int)(20000.0 / 512) + 2;
            for (int i = 0; i < buffer.Length; i += 2)
            {
                Assert.True(Math.Abs(buffer[i] - previousLeft) <= allowed, "left jumps");
                Assert.True(Math.Abs(buffer[i + 1] - previousRight) <= allowed, "right jumps");
                previousLeft = buffer[i];
                previousRight = buffer[i + 1];
            }
            Assert.Near(left, buffer[^2], 3);
        }
        Assert.Near(20000 * Center, full, 3);
        // The target holds in the next block.
        output.Render(buffer);
        Assert.Near(10000 * Center, buffer[0], 3);
        Assert.Near(10000 * Center, buffer[^2], 3);
    }

    [Test]
    public void SetVoiceIgnoresStaleHandlesAndBadValues()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        int first = sounds.Play(Constant(10000), AudioBus.Sfx, loop: true);
        output.Level();
        sounds.SetVoice(first, float.NaN);
        sounds.SetVoice(first, 0, float.PositiveInfinity);
        sounds.SetVoice(0, 0);
        sounds.SetVoice(first + 256, 0);
        sounds.SetVoice(255, 0);
        output.Level();
        Assert.Near(10000 * Center, output.Level(), 3);
    }

    [Test]
    public void FirstTrackStartsAtOnceAndSwitchingNeedsAStableRequest()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        AudioClip day = Constant(10000);
        AudioClip cave = Constant(4000);
        Assert.Equal(4.0, sounds.Music.SwitchDelay);
        sounds.Music.Want(day);
        Assert.Near(10000 * Center, output.Level(), 3);

        void Frames(AudioClip? want, int halfSeconds)
        {
            for (int i = 0; i < halfSeconds; i++)
            {
                sounds.Music.Want(want);
                sounds.Update(0.5);
            }
        }

        Frames(cave, 7);
        Assert.Near(10000 * Center, output.Level(), 3);
        Frames(day, 1);
        Frames(cave, 7); // the change back started the wait again
        Assert.Near(10000 * Center, output.Level(), 3);
        Frames(cave, 1);
        Assert.Near(4000 * Center, output.Level(), 3);

        Frames(null, 8);
        Assert.Equal(0, output.Level());
        sounds.Music.Want(day);
        Assert.Near(10000 * Center, output.Level(), 3);
    }

    [Test]
    public void MusicVolumeChangesThePlayingTrack()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        sounds.Music.Want(Constant(10000));
        output.Level();
        sounds.Music.Volume = 0.5f;
        sounds.Music.Volume = float.NaN;
        output.Level();
        Assert.Equal(0.5f, sounds.Music.Volume);
        Assert.Near(5000 * Center, output.Level(), 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => sounds.Music.SwitchDelay = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => sounds.Music.SwitchDelay = double.NaN);
    }

    [Test]
    public void PlayAtUsesTheListener()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        AudioClip clip = Constant(10000, 10000);
        sounds.SetListener(new Double3(100, 0, 0), 0);
        sounds.SetListener(new Double3(double.NaN, 0, 0), 0);
        Assert.Equal(-1, sounds.PlayAt(clip, Double3.Zero, AudioBus.Sfx));
        Assert.Equal(-1, sounds.PlayAt(clip, new Double3(double.NaN, 0, 0), AudioBus.Sfx));
        Assert.Equal(-1, sounds.PlayAt(clip, new Double3(100, 0, 1), AudioBus.Sfx, range: double.NaN));
        Assert.Equal(-1, sounds.PlayAt(clip, new Double3(100, 0, 1), AudioBus.Sfx, volume: float.NaN));
        // Yaw 0 faces +Z, so -X is to the right.
        Assert.True(sounds.PlayAt(clip, new Double3(95, 0, 0), AudioBus.Sfx, range: 10) > 0);
        var buffer = new short[200];
        output.Render(buffer);
        Assert.Equal((short)0, buffer[100]);
        Assert.Near(2500, buffer[101], 3);
    }

    [Test]
    public void PitchSpreadRepeatsBetweenRuns()
    {
        static short[] Run()
        {
            (SoundSystem sounds, FakeOutput output) = Make();
            var ramp = new short[20000];
            for (int i = 0; i < ramp.Length; i++) ramp[i] = (short)i;
            sounds.Play(new AudioClip(ramp, 1, 44100), AudioBus.Sfx, pitchSpread: 0.5f);
            var buffer = new short[2000];
            output.Render(buffer);
            return buffer;
        }

        short[] first = Run();
        Assert.SequenceEqual(first, Run());
        Assert.NotEqual((short)(999 * Center), first[^2]);
    }

    [Test]
    public void PlayingAndUpdatingAllocateNothing()
    {
        (SoundSystem sounds, FakeOutput output) = Make();
        AudioClip effect = Constant(100);
        AudioClip day = Constant(200);
        AudioClip night = Constant(300);
        var buffer = new short[1024];
        sounds.Music.SwitchDelay = 0.05;
        using NoGcScope noGc = NoGcScope.Enter();

        void Frame(int i)
        {
            int voice = sounds.Play(effect, AudioBus.Sfx, pitchSpread: 0.1f);
            sounds.PlayAt(effect, new Double3(1, 0, 1), AudioBus.Sfx);
            sounds.SetVoice(voice, 0.5f, 0.2f);
            sounds.Music.Want(i / 20 % 2 == 0 ? day : night);
            sounds.Update(0.016);
            output.Render(buffer);
            sounds.Stop(voice);
        }

        for (int i = 0; i < 100; i++) Frame(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Frame(i);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Test]
    public void StepsFollowTheDistanceWalked()
    {
        var timer = new StepTimer(1.0);
        Assert.False(timer.Advance(0.6, true));
        Assert.True(timer.Advance(0.6, true));
        Assert.False(timer.Advance(0.7, true)); // 0.2 was carried over
        Assert.False(timer.Advance(5, false));
        Assert.False(timer.Advance(0.9, true));
        Assert.False(timer.Advance(double.NaN, true));
        Assert.False(timer.Advance(-3, true));
        Assert.True(timer.Advance(50.5, true)); // one step per call
        Assert.False(timer.Advance(0.5, true));

        StepTimer none = default;
        Assert.False(none.Advance(100, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new StepTimer(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new StepTimer(double.PositiveInfinity));
    }
}
