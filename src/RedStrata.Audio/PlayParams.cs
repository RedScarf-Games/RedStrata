namespace RedStrata.Audio;

/// <summary>Parameters for starting a voice. Pan is -1 (left) to 1 (right); Pitch 1 is normal speed.</summary>
public readonly record struct PlayParams(float Volume, float Pitch, float Pan, AudioBus Bus, bool Loop)
{
    /// <summary>Full volume, normal pitch, centered, on the Sfx bus, not looping.</summary>
    public static PlayParams Default => new PlayParams(1f, 1f, 0f, AudioBus.Sfx, false);
}
