using System;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;

namespace RedStrata.Platform.Win32.Audio;

/// <summary>
/// 16-bit PCM output on the default sound device. It needs no device to exist: while there is none, or after it was unplugged, the callback
/// runs on at normal speed without being heard, and the sound comes back within about a second of a device.
/// </summary>
public sealed class WinMmAudioOutput : IAudioOutput
{
    private const int BufferCount = 4;
    private const int FramesPerBuffer = 1024;
    private const int RetryMilliseconds = 1000;

    /// <summary>A device that finishes no buffer for this long is gone. The buffers together last less than a tenth of a second.</summary>
    private const int StallMilliseconds = 1000;

    private readonly IWaveDevice _device;
    private readonly Logger _log;
    private readonly int _bufferMilliseconds;
    private readonly object _gate = new();
    private IAudioRenderCallback? _callback;
    private Thread? _thread;
    private volatile bool _exit;
    private bool _disposed;

    // Audio thread.
    private long _retryAt;
    private long _lastDone;
    private bool _silenceReported;
    private bool _errorReported;

    internal WinMmAudioOutput(AudioFormat format, IWaveDevice device, Logger log)
    {
        Format = format;
        _device = device;
        _log = log;
        _bufferMilliseconds = Math.Max(1, FramesPerBuffer * 1000 / format.SampleRate);
    }

    /// <inheritdoc />
    public AudioFormat Format { get; }

    /// <inheritdoc />
    public bool IsRunning => _thread is not null;

    /// <summary>Returns false (and null) only for a format that is not supported. A missing device is not an error, see the class.</summary>
    public static bool TryCreate(AudioFormat format, out WinMmAudioOutput? output, Logger log = default)
    {
        bool valid = format.SampleRate is >= 8000 and <= 192000 && format.Channels is >= 1 and <= 8;
        output = valid ? new WinMmAudioOutput(format, new WaveOutDevice(format, BufferCount, FramesPerBuffer), log) : null;
        return valid;
    }

    /// <inheritdoc />
    public void Start(IAudioRenderCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                return;
            }

            _callback = callback;
            _exit = false;
            _retryAt = 0;
            _thread = new Thread(AudioThread) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "RedStrata.WinMm" };
            _thread.Start();
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_gate)
        {
            if (_thread is null)
            {
                return;
            }

            _exit = true;
            _device.Wake();
            _thread.Join();
            _thread = null;
            _callback = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                Stop();
                _disposed = true;
                _device.Dispose();
            }
        }
    }

    private void AudioThread()
    {
        try
        {
            while (!_exit)
            {
                if (_device.IsOpen)
                {
                    Refill();
                }
                else if (Environment.TickCount64 >= _retryAt)
                {
                    Open();
                }
                else
                {
                    // Sounds and music go on, so nothing piles up until a device is there.
                    _device.Wait(_bufferMilliseconds);
                    Render(0);
                }
            }
        }
        catch (Exception e)
        {
            _log.Error("The sound output stopped because of an error.", e);
        }
        finally
        {
            _device.Close();
        }
    }

    private void Open()
    {
        uint error = _device.Open();
        if (error != 0)
        {
            Lost(error);
            return;
        }

        _lastDone = Environment.TickCount64;
        for (int i = 0; i < _device.BufferCount; i++)
        {
            if (!Play(i))
            {
                return;
            }
        }

        if (_silenceReported)
        {
            _silenceReported = false;
            _log.Info("There is a sound device again.");
        }
    }

    private void Refill()
    {
        _device.Wait(100);
        for (int i = 0; i < _device.BufferCount && !_exit; i++)
        {
            if (_device.IsDone(i))
            {
                _lastDone = Environment.TickCount64;
                if (!Play(i))
                {
                    return;
                }
            }
        }

        if (Environment.TickCount64 - _lastDone > StallMilliseconds)
        {
            Lost(0);
        }
    }

    private bool Play(int buffer)
    {
        Render(buffer);
        uint error = _device.Write(buffer);
        if (error != 0)
        {
            Lost(error);
        }

        return error == 0;
    }

    private void Lost(uint error)
    {
        _device.Close();
        _retryAt = Environment.TickCount64 + RetryMilliseconds;
        if (!_silenceReported)
        {
            _silenceReported = true;
            _log.Warn($"There is no sound device, or it does not play any more (error {error}). The game goes on without sound until there is one.");
        }
    }

    private void Render(int buffer)
    {
        Span<short> samples = _device.Buffer(buffer);
        samples.Clear();
        try
        {
            _callback!.Render(samples);
        }
        catch (Exception e)
        {
            samples.Clear();
            if (!_errorReported)
            {
                _errorReported = true;
                _log.Error("The sound mixer failed, so sounds are missing. Later errors of it are not logged.", e);
            }
        }
    }
}
