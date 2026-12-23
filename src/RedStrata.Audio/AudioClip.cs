using System;

namespace RedStrata.Audio;

/// <summary>Immutable 16-bit interleaved PCM clip (mono or stereo).</summary>
public sealed class AudioClip
{
    private readonly short[] _samples;

    /// <summary>Creates a clip; the array is used directly and must not be modified afterwards.</summary>
    public AudioClip(short[] samples, int channels, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (channels < 1 || channels > 2) throw new ArgumentOutOfRangeException(nameof(channels), "Channels must be 1 or 2.");
        if (sampleRate < 8000 || sampleRate > 96000) throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be 8000..96000.");
        if (samples.Length % channels != 0) throw new ArgumentException("Sample count must be a multiple of channels.", nameof(samples));
        _samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
    }

    /// <summary>1 or 2.</summary>
    public int Channels { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Number of frames (samples per channel).</summary>
    public int FrameCount => _samples.Length / Channels;

    internal short[] Samples => _samples;
}
