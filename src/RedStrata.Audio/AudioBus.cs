namespace RedStrata.Audio;

/// <summary>Mix buses. Master scales every voice; Count is the number of buses.</summary>
public enum AudioBus : byte
{
    Master,
    Music,
    Sfx,
    Ui,
    Ambience,
    Count,
}
