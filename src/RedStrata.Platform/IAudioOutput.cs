using System;

namespace RedStrata.Platform;

/// <summary>PCM output format (16-bit interleaved).</summary>
public readonly record struct AudioFormat(int SampleRate, int Channels);

/// <summary>Produces audio; called from the audio thread.</summary>
public interface IAudioRenderCallback
{
    /// <summary>Fills the interleaved 16-bit buffer. Must not allocate or block.</summary>
    void Render(Span<short> interleaved);
}

/// <summary>A platform audio device.</summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Output format.</summary>
    AudioFormat Format { get; }

    /// <summary>True between Start and Stop/Dispose.</summary>
    bool IsRunning { get; }

    /// <summary>Starts pulling audio from the callback.</summary>
    void Start(IAudioRenderCallback callback);

    /// <summary>Stops output.</summary>
    void Stop();
}

/// <summary>Audio output that renders nothing (headless, tests, fallback).</summary>
public sealed class NullAudioOutput : IAudioOutput
{
    private IAudioRenderCallback? _callback;

    /// <inheritdoc />
    public AudioFormat Format { get; } = new AudioFormat(44100, 2);

    /// <inheritdoc />
    public bool IsRunning { get; private set; }

    /// <summary>The callback given to Start, or null.</summary>
    public IAudioRenderCallback? Callback => _callback;

    /// <inheritdoc />
    public void Start(IAudioRenderCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
        IsRunning = true;
    }

    /// <inheritdoc />
    public void Stop() => IsRunning = false;

    /// <inheritdoc />
    public void Dispose() => IsRunning = false;
}
