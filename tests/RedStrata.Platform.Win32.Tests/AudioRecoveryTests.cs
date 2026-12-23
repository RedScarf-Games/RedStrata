using System;
using System.Collections.Generic;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Audio;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

/// <summary>What the sound output does when devices come and go. The device is a fake, the thread is real.</summary>
public sealed class AudioRecoveryTests
{
    private enum State
    {
        Works,
        Missing,
        WriteFails,
        Hangs,
    }

    private sealed class FakeDevice : IWaveDevice
    {
        private readonly short[] _samples = new short[64];
        private readonly bool[] _playing = new bool[4];
        private readonly AutoResetEvent _wake = new(false);
        public volatile State State;
        public int Opens, Heard;
        public volatile bool Disposed;

        public int BufferCount => 4;

        public bool IsOpen { get; private set; }

        public uint Open()
        {
            Assert.False(IsOpen);
            Interlocked.Increment(ref Opens);
            Array.Clear(_playing);
            IsOpen = State != State.Missing;
            return IsOpen ? 0u : 2u;
        }

        public void Close() => IsOpen = false;

        public Span<short> Buffer(int index) => _samples;

        public bool IsDone(int index) => _playing[index] && State != State.Hangs;

        public uint Write(int index)
        {
            Assert.True(IsOpen);
            if (State == State.WriteFails)
            {
                return 6;
            }

            _playing[index] = true;
            Volatile.Write(ref Heard, Heard + (_samples[0] != 0 ? 1 : 0));
            return 0;
        }

        public void Wait(int milliseconds) => _wake.WaitOne(Math.Min(milliseconds, 2));

        public void Wake() => _wake.Set();

        public void Dispose() => Disposed = true;
    }

    private sealed class Mixer : IAudioRenderCallback
    {
        public int Calls;
        public volatile bool Fails;

        public void Render(Span<short> interleaved)
        {
            Interlocked.Increment(ref Calls);
            interleaved[0] = 1;
            if (Fails)
            {
                throw new InvalidOperationException("mixer");
            }
        }
    }

    private sealed class ListSink : ILogSink
    {
        private readonly List<string> _lines = new();

        public string All
        {
            get
            {
                lock (_lines)
                {
                    return string.Join('|', _lines);
                }
            }
        }

        public void Write(LogLevel level, string category, string message, Exception? error)
        {
            lock (_lines)
            {
                _lines.Add($"{level} {message[..Math.Min(message.Length, 24)]}");
            }
        }
    }

    private const string Lost = "Warning There is no sound device", Back = "Info There is a sound device ";

    private readonly FakeDevice _device = new();
    private readonly Mixer _mixer = new();
    private readonly ListSink _log = new();

    private WinMmAudioOutput Start()
    {
        var output = new WinMmAudioOutput(new AudioFormat(44100, 2), _device, new Logger(_log, "Audio"));
        output.Start(_mixer);
        return output;
    }

    private static void Until(Func<bool> done, string what) => Assert.True(SpinWait.SpinUntil(done, 10_000), what);

    private void HearsMore()
    {
        int heard = Volatile.Read(ref _device.Heard);
        Until(() => Volatile.Read(ref _device.Heard) > heard + 8, "no sound");
    }

    [Test]
    public void StartsWhenADeviceAppears()
    {
        _device.State = State.Missing;
        using WinMmAudioOutput output = Start();
        Until(() => Volatile.Read(ref _mixer.Calls) > 20, "the mixer stands still");
        Assert.Equal((0, true), (_device.Heard, output.IsRunning));
        _device.State = State.Works;
        HearsMore();
        Assert.Equal($"{Lost}|{Back}", _log.All);
    }

    [Test]
    public void ReopensAfterTheDeviceIsGone()
    {
        using WinMmAudioOutput output = Start();
        HearsMore();
        Assert.Equal("", _log.All);
        foreach (State problem in new[] { State.WriteFails, State.Hangs })
        {
            int opens = Volatile.Read(ref _device.Opens);
            _device.State = problem;
            Until(() => _log.All.EndsWith(Lost, StringComparison.Ordinal), "not noticed");
            _device.State = State.Works;
            Until(() => Volatile.Read(ref _device.Opens) > opens, "not opened again");
            HearsMore();
        }

        Assert.Equal($"{Lost}|{Back}|{Lost}|{Back}", _log.All);
    }

    [Test]
    public void TheFirstMixerErrorIsLoggedOnce()
    {
        using (WinMmAudioOutput output = Start())
        {
            _mixer.Fails = true;
            int calls = Volatile.Read(ref _mixer.Calls);
            Until(() => Volatile.Read(ref _mixer.Calls) > calls + 10, "the mixer stands still");
            _mixer.Fails = false;
            HearsMore();
        }

        Assert.Equal("Error The sound mixer failed, ", _log.All);
        Assert.True(_device.Disposed && !_device.IsOpen);
    }
}
