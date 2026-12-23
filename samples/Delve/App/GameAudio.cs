using System;
using Delve.Assets;
using Delve.Game;
using RedStrata.Assets;
using RedStrata.Audio;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;

namespace Delve;

/// <summary>Game-thread audio: sound effects from game events, footsteps and music selection.</summary>
internal sealed class GameAudio : IDisposable
{
    private const double Stride = 1.63; // metres; 0.38 s at walking speed
    private const float PitchSpread = 0.08f;

    private enum Track { None, Ambient1, Ambient2, Cave }

    private readonly SoundSystem _sounds;
    private readonly AudioClip?[] _byGameSound;
    private readonly AudioClip?[] _music = new AudioClip?[4];

    private StepTimer _steps = new(Stride);
    private Double3 _prevFeet;
    private bool _hasPrevFeet;

    /// <param name="assets">Has all sounds.</param>
    /// <param name="open">Opens the sound device, see <see cref="GamePlatform.CreateAudio"/>. Null: silence.</param>
    /// <param name="log">Gets the problems of the device.</param>
    public GameAudio(DelveAssets assets, Func<AudioFormat, Logger, IAudioOutput?>? open, Logger log)
    {
        ArgumentNullException.ThrowIfNull(assets);
        _byGameSound = new AudioClip?[(int)GameSound.Count];
        for (int g = 1; g < (int)GameSound.Count; g++)
        {
            string name = DelveSounds.ForGameSound(((GameSound)g).ToString());
            _byGameSound[g] = Clip(assets, name);
        }
        _music[(int)Track.Ambient1] = Clip(assets, "music/ambient_1");
        _music[(int)Track.Ambient2] = Clip(assets, "music/ambient_2");
        _music[(int)Track.Cave] = Clip(assets, "music/cave");

        // Sound that is off on purpose gets a silent device: no device at all is worth a warning.
        _sounds = new SoundSystem(open is null ? static _ => new NullAudioOutput() : format => open(format, log), log);
        _sounds.Music.Volume = 0.6f;
    }

    private static AudioClip Clip(DelveAssets assets, string name)
    {
        PcmAudioData sound = assets.Sound(name);
        return new AudioClip(sound.Samples, sound.Channels, sound.SampleRate);
    }

    public void ApplySettings(DelveSettings s)
    {
        _sounds.SetVolume(AudioBus.Master, (float)s.MasterVolume);
        _sounds.SetVolume(AudioBus.Music, (float)s.MusicVolume);
        _sounds.SetVolume(AudioBus.Sfx, (float)s.SfxVolume);
        _sounds.SetVolume(AudioBus.Ui, (float)s.SfxVolume);
        _sounds.SetVolume(AudioBus.Ambience, (float)s.SfxVolume);
    }

    /// <summary>Where events are heard from. Call before <see cref="OnEvent"/>.</summary>
    public void SetListener(in PlayerView listener) => _sounds.SetListener(listener.Eye, listener.Yaw);

    public void OnEvent(in GameEvent e)
    {
        if ((int)e.Sound >= _byGameSound.Length || _byGameSound[(int)e.Sound] is not { } clip) return;
        float spread = HasPitchVariation(e.Sound) ? PitchSpread : 0f;
        if (IsUnspatialised(e.Sound) || e.Position == Double3.Zero) _sounds.Play(clip, AudioBus.Sfx, 1f, spread);
        else _sounds.PlayAt(clip, e.Position, AudioBus.Sfx, 1f, spread);
    }

    private static bool IsUnspatialised(GameSound s) => s is GameSound.Click or GameSound.Pickup or GameSound.Craft
        or GameSound.Eat or GameSound.Hurt or GameSound.Death or GameSound.Win or GameSound.Swing;

    private static bool HasPitchVariation(GameSound s) => s is GameSound.DigStone or GameSound.DigDirt or GameSound.DigWood
        or GameSound.DigLeaves or GameSound.StepStone or GameSound.StepGrass or GameSound.Hit or GameSound.MobHurt;

    public void Update(double dt, in PlayerView view, bool inMenu, double daylight)
    {
        UpdateFootsteps(view, inMenu);
        _sounds.Music.Want(_music[(int)ChooseTrack(view, inMenu, daylight)]);
        _sounds.Update(dt);
    }

    private void UpdateFootsteps(in PlayerView view, bool inMenu)
    {
        double metres = 0;
        if (_hasPrevFeet)
        {
            double dx = view.Feet.X - _prevFeet.X;
            double dz = view.Feet.Z - _prevFeet.Z;
            metres = Math.Sqrt(dx * dx + dz * dz);
        }
        _prevFeet = view.Feet;
        _hasPrevFeet = !inMenu; // the next world may be somewhere else

        bool walking = !inMenu && view.OnGround && !view.InFluid;
        if (!_steps.Advance(metres, walking)) return;
        GameSound step = view.Feet.Y > 58 ? GameSound.StepGrass : GameSound.StepStone;
        if (_byGameSound[(int)step] is { } clip) _sounds.Play(clip, AudioBus.Sfx, 0.45f, PitchSpread);
    }

    private static Track ChooseTrack(in PlayerView view, bool inMenu, double daylight)
    {
        if (inMenu) return Track.Ambient1;
        if (view.Feet.Y < 50) return Track.Cave;
        return daylight >= 0.5 ? Track.Ambient1 : Track.Ambient2;
    }

    public void Dispose() => _sounds.Dispose();
}
