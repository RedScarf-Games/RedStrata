using System;
using System.Threading;
using Android.Media;
using Java.Nio;
using RedStrata.Core.Diagnostics;
using AndroidProcess = Android.OS.Process;
using AndroidThreadPriority = Android.OS.ThreadPriority;

namespace RedStrata.Platform.Android;

/// <summary>
/// Stereo 16 bit sound through an <see cref="AudioTrack"/> at the native rate of the device, fed by one thread. The activity pauses it while the
/// game is not in front, so games need no code for that.
/// </summary>
internal sealed unsafe class AudioTrackOutput : IAudioOutput
{
    private const int BytesPerFrame = 4;

    private readonly Logger _log;
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly AudioTrack _track;
    private readonly ByteBuffer _buffer;
    private readonly int _frames;
    private readonly ManualResetEventSlim _playing;
    private readonly Action<AudioTrackOutput> _disposed;
    private readonly object _gate = new();
    private Thread? _thread;
    private volatile bool _running;
    private bool _paused; // Guarded by _gate.
    private bool _stopped; // Guarded by _gate. A stopped output never blocks its thread again.
    private bool _abandoned; // The thread did not end, so the track and the buffer stay.

    private AudioTrackOutput(AudioTrack track, int rate, int frames, bool paused, Logger log, Action<AudioTrackOutput> disposed)
    {
        _track = track;
        _frames = frames;
        _log = log;
        _disposed = disposed;
        _paused = paused;
        _playing = new ManualResetEventSlim(!paused);
        _buffer = ByteBuffer.AllocateDirect(frames * BytesPerFrame)!;
        Format = new AudioFormat(rate, 2);
    }

    public AudioFormat Format { get; }

    public bool IsRunning => _running;

    /// <summary>Returns null if the device gives no track.</summary>
    public static AudioTrackOutput? TryCreate(int burstFrames, Logger log, Action<AudioTrackOutput> disposed)
    {
        try
        {
            int rate = AudioTrack.GetNativeOutputSampleRate(global::Android.Media.Stream.Music);
            if (rate is < 8000 or > 192000)
            {
                rate = 48000;
            }

            int minimum = AudioTrack.GetMinBufferSize(rate, ChannelOut.Stereo, Encoding.Pcm16bit);
            int frames = Math.Clamp(Math.Max(burstFrames * 2, rate / 50), 64, rate / 4);
            AudioTrack track = new AudioTrack.Builder()
                .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.Game)!.SetContentType(AudioContentType.Sonification)!.Build()!)
                .SetAudioFormat(new global::Android.Media.AudioFormat.Builder()
                    .SetSampleRate(rate)!.SetEncoding(Encoding.Pcm16bit)!.SetChannelMask(ChannelOut.Stereo)!.Build()!)
                .SetBufferSizeInBytes(Math.Max(minimum, frames * BytesPerFrame))
                .SetTransferMode(AudioTrackMode.Stream)
                .Build();
            return new AudioTrackOutput(track, rate, frames, paused: false, log, disposed);
        }
        catch (Exception e) when (e is Java.Lang.Exception or ArgumentException or InvalidOperationException)
        {
            log.Warn("No sound output could be opened.", e);
            return null;
        }
    }

    public void Start(IAudioRenderCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_gate)
        {
            if (_thread is not null)
            {
                return;
            }

            _stopped = false;
            _running = true;
            if (_paused)
            {
                _playing.Reset();
            }
            else
            {
                _playing.Set();
                _track.Play();
            }

            _thread = new Thread(() => Run(callback)) { IsBackground = true, Name = "Audio" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            thread = _thread;
            _thread = null;
            _running = false;
            _stopped = true;
            _playing.Set();
            if (thread is not null)
            {
                _track.Pause(); // Ends a blocking write.
                _track.Flush();
            }
        }

        if (thread is not null && !thread.Join(StopTimeout))
        {
            _abandoned = true;
            _log.Warn("The sound thread did not end in time.");
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            _paused = paused;
            if (_stopped)
            {
                return;
            }

            if (paused)
            {
                _playing.Reset();
                if (_running)
                {
                    _track.Pause();
                }
            }
            else
            {
                if (_running)
                {
                    _track.Play();
                }

                _playing.Set();
            }
        }
    }

    public void Dispose()
    {
        Stop();
        _disposed(this);
        if (!_abandoned)
        {
            _track.Release();
            _buffer.Dispose();
        }
    }

    private void Run(IAudioRenderCallback callback)
    {
        AndroidProcess.SetThreadPriority(AndroidThreadPriority.Audio);
        short* samples = (short*)_buffer.GetDirectBufferAddress();
        var span = new Span<short>(samples, _frames * 2);
        int size = _frames * BytesPerFrame;
        try
        {
            while (_running)
            {
                _playing.Wait();
                if (!_running)
                {
                    break;
                }

                _buffer.Clear();
                callback.Render(span);

                // A write returns early when the track is paused; the rest is written after it plays again.
                while (_running && _buffer.Position() < size)
                {
                    int written = _track.Write(_buffer, size - _buffer.Position(), WriteMode.Blocking);
                    if (written < 0)
                    {
                        _log.Warn($"The sound output failed with error {written}.");
                        _running = false;
                    }
                    else if (written == 0)
                    {
                        _playing.Wait();
                        Thread.Sleep(1);
                    }
                }
            }
        }
        catch (Exception e)
        {
            _log.Error("The sound stopped because of an error.", e);
            _running = false;
        }
    }
}
