using System;

namespace RedStrata.Audio;

/// <summary>
/// One looping track on the music bus. Say every frame which track fits with <see cref="Want"/>. With nothing playing it
/// starts at once; otherwise the request has to stay the same for <see cref="SwitchDelay"/> seconds, so that music does
/// not flip at the border of two areas. Time passes in <see cref="SoundSystem.Update"/>.
/// </summary>
public sealed class MusicPlayer
{
    private readonly SoundSystem _sounds;
    private AudioClip? _wanted;
    private AudioClip? _playing;
    private int _voice = -1;
    private double _wantedFor;
    private float _volume = 1f;
    private double _switchDelay = 4;

    internal MusicPlayer(SoundSystem sounds) => _sounds = sounds;

    /// <summary>Seconds a new request must stay stable before it replaces the playing track.</summary>
    public double SwitchDelay
    {
        get => _switchDelay;
        set
        {
            if (!(value >= 0)) throw new ArgumentOutOfRangeException(nameof(value));
            _switchDelay = value;
        }
    }

    /// <summary>Volume of the track, on top of the music bus volume. Non-finite values are ignored.</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!float.IsFinite(value)) return;
            _volume = Math.Clamp(value, 0f, 16f);
            if (_voice > 0) _sounds.SetVoice(_voice, _volume);
        }
    }

    /// <summary>The track that fits now; null for no music.</summary>
    public void Want(AudioClip? track)
    {
        if (!ReferenceEquals(track, _wanted))
        {
            _wanted = track;
            _wantedFor = 0;
        }
        if (_playing is null) Start();
    }

    internal void Update(double dt)
    {
        _wantedFor += dt;
        if (ReferenceEquals(_wanted, _playing)) return;
        if (_playing is not null && _wantedFor < _switchDelay) return;
        Start();
    }

    private void Start()
    {
        if (_voice > 0) _sounds.Stop(_voice);
        _voice = _wanted is null ? -1 : _sounds.Play(_wanted, AudioBus.Music, _volume, loop: true);
        // A track that found no voice counts as not playing and is tried again.
        _playing = _voice > 0 ? _wanted : null;
    }
}
