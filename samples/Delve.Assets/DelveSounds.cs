using System;
using System.Text;

namespace Delve.Assets;

/// <summary>Names and format of the generated Delve sounds.</summary>
public static class DelveSounds
{
    /// <summary>Sample rate of every generated sound (mono, 16-bit).</summary>
    public const int SampleRate = 22050;

    /// <summary>Asset names: sound effects in GameSound order, then music loops.</summary>
    public static readonly string[] Names =
    [
        "sounds/dig_stone", "sounds/dig_dirt", "sounds/dig_wood", "sounds/dig_leaves",
        "sounds/break_stone", "sounds/break_dirt", "sounds/break_wood", "sounds/place",
        "sounds/step_stone", "sounds/step_grass", "sounds/hurt", "sounds/death", "sounds/eat",
        "sounds/pickup", "sounds/craft", "sounds/furnace_lit", "sounds/swing", "sounds/hit",
        "sounds/mob_growl", "sounds/mob_hurt", "sounds/mob_death", "sounds/critter_chirp",
        "sounds/splash", "sounds/lava_bubble", "sounds/click", "sounds/win",
        "music/ambient_1", "music/ambient_2", "music/cave",
    ];

    /// <summary>Maps a GameSound member name such as "DigStone" to "sounds/dig_stone".</summary>
    public static string ForGameSound(string enumMemberName)
    {
        ArgumentException.ThrowIfNullOrEmpty(enumMemberName);
        var sb = new StringBuilder("sounds/", 7 + enumMemberName.Length + 4);
        for (int i = 0; i < enumMemberName.Length; i++)
        {
            char c = enumMemberName[i];
            if (char.IsUpper(c))
            {
                if (i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
