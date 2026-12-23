using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;

namespace RedStrata.Audio;

/// <summary>
/// The game's sound: owns the output device and the mixer. Call it from the main thread; the mixer runs on the device
/// thread. Without a device everything still works and nothing is heard: Play returns -1.
/// </summary>
public sealed class SoundSystem : IDisposable
{
    private const float Inaudible = 0.01f;
    private const double MaxPitchSpread = 0.9;

    private readonly Logger _log;
    private IAudioOutput? _output;
    private AudioMixer? _mixer;
    private Double3 _ear;
    private double _yaw;
    private uint _pitchCounter; // seeded by its start value, so a run repeats
    private bool _paused;

    /// <summary>
    /// <paramref name="createOutput"/> opens the device for the requested format. A null factory, a null result or an
    /// exception gives silence and one warning.
    /// </summary>
    public SoundSystem(Func<AudioFormat, IAudioOutput?>? createOutput, Logger log, int voices = 32)
    {
        if (voices < 1 || voices > 255) throw new ArgumentOutOfRangeException(nameof(voices));
        _log = log;
        Music = new MusicPlayer(this);

        IAudioOutput? output = null;
        try
        {
            output = createOutput?.Invoke(new AudioFormat(44100, 2));
            if (output is null)
            {
                log.Warn("No audio device; running silent.");
                return;
            }
            var mixer = new AudioMixer(output.Format, voices);
            output.Start(mixer);
            _output = output;
            _mixer = mixer;
        }
        catch (Exception e)
        {
            log.Warn("Audio device failed; running silent.", e);
            Close(output);
        }
    }

    /// <summary>True when there is no device.</summary>
    public bool IsSilent => _output is null;

    public MusicPlayer Music { get; }

    /// <summary>
    /// Silence while the app is in the background or a menu is open. The device keeps running and voices hold their
    /// position. One-shot sounds started while paused are dropped.
    /// </summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            if (_mixer is not null) _mixer.Paused = value;
        }
    }

    /// <summary>Where <see cref="PlayAt"/> is heard from. Yaw as in <see cref="AudioSpatial"/>.</summary>
    public void SetListener(Double3 ear, double yaw)
    {
        if (!IsFinite(ear) || !double.IsFinite(yaw)) return;
        _ear = ear;
        _yaw = yaw;
    }

    /// <summary>
    /// Plays without a position. Returns a voice for <see cref="SetVoice"/> and <see cref="Stop"/>, or -1. A
    /// <c>pitchSpread</c> of 0.08 varies the speed by up to 8 % each way.
    /// </summary>
    public int Play(AudioClip clip, AudioBus bus, float volume = 1, float pitchSpread = 0, bool loop = false)
    {
        ArgumentNullException.ThrowIfNull(clip);
        return Start(clip, bus, volume, pitchSpread, 0f, loop);
    }

    /// <summary>Plays once at a world position, quieter with distance. -1 when it is too far to be heard.</summary>
    public int PlayAt(AudioClip clip, Double3 source, AudioBus bus, float volume = 1, float pitchSpread = 0, double range = 24)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (!IsFinite(source) || !double.IsFinite(range)) return -1;
        AudioSpatial.Attenuate(_ear, _yaw, source, range, out float attenuation, out float pan);
        float heard = volume * attenuation;
        if (!(heard >= Inaudible)) return -1;
        return Start(clip, bus, heard, pitchSpread, pan, loop: false);
    }

    /// <summary>Changes a running voice without a click, for loops such as rain, wind or fire.</summary>
    public void SetVoice(int voice, float volume, float pan = 0) => _mixer?.SetVoice(voice, volume, pan);

    public void Stop(int voice) => _mixer?.Stop(voice);

    public void SetVolume(AudioBus bus, float volume)
    {
        if (float.IsFinite(volume)) _mixer?.SetBusVolume(bus, Math.Clamp(volume, 0f, 16f));
    }

    /// <summary>Call once per frame; drives <see cref="Music"/>.</summary>
    public void Update(double dt)
    {
        if (double.IsFinite(dt) && dt >= 0) Music.Update(dt);
    }

    public void Dispose()
    {
        IAudioOutput? output = _output;
        _output = null;
        _mixer = null;
        Close(output);
    }

    private int Start(AudioClip clip, AudioBus bus, float volume, float pitchSpread, float pan, bool loop)
    {
        if (_mixer is null || (_paused && !loop)) return -1;
        float pitch = 1f;
        if (pitchSpread > 0)
        {
            float spread = (float)Math.Min(pitchSpread, MaxPitchSpread);
            pitch += spread * (2f * NextUnit() - 1f);
        }
        return _mixer.Play(clip, new PlayParams(volume, pitch, pan, bus, loop));
    }

    /// <summary>Cheap counter-based hash mapped to [0,1).</summary>
    private float NextUnit()
    {
        uint x = ++_pitchCounter * 0x9E3779B9u;
        x ^= x >> 16;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return (x >> 8) * (1f / 16777216f);
    }

    private void Close(IAudioOutput? output)
    {
        if (output is null) return;
        try
        {
            output.Stop();
            output.Dispose();
        }
        catch (Exception e)
        {
            _log.Warn("Audio device did not close cleanly.", e);
        }
    }

    private static bool IsFinite(Double3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
