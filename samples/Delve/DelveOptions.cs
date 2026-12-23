using System;
using System.Globalization;

namespace Delve;

/// <summary>Parsed command-line options for the sample.</summary>
public sealed class DelveOptions
{
    /// <summary>Usage text printed on argument errors.</summary>
    public const string Usage = "usage: Delve [--save <dir>] [--world <name>] [--saves <root>] [--pak <file>] [--mute] [--seed <n>] [--seconds <n>] [--show] [--screenshot <file.png|file.bmp>] [--autoplay] [--screen menu|pause|settings|inventory] [--at heart] [--size <width>x<height>] [--touch <density>]";

    private const double MaxSeconds = 86400.0;
    private const int MaxSide = 8192;
    private const float MinDensity = 0.5f, MaxDensity = 6;

    /// <summary>Explicit save directory for direct play, or null.</summary>
    public string? SaveDir { get; private set; }

    /// <summary>Root folder that holds all worlds and settings.json (default ./saves). Relative to the data directory of the platform.</summary>
    public string SavesRoot { get; private set; } = "./saves";

    /// <summary>Optional asset pak path; null uses content/delve.rspak next to the executable.</summary>
    public string? PakPath { get; private set; }

    /// <summary>True to disable all sound.</summary>
    public bool Mute { get; private set; }

    /// <summary>World name for direct play, or null.</summary>
    public string? WorldName { get; private set; }

    /// <summary>True when the game starts a world immediately instead of showing the main menu.</summary>
    public bool DirectPlay => StartScreen != "menu" && (SaveDir != null || WorldName != null || Autoplay || Seconds > 0);

    /// <summary>Screen opened at startup for screenshot checks: menu, pause, settings or inventory; null for none.</summary>
    public string? StartScreen { get; private set; }

    /// <summary>Debug start position: "heart" places the player in the Ember Heart chamber; null for the save's position.</summary>
    public string? StartAt { get; private set; }

    /// <summary>World seed (default 20261219).</summary>
    public ulong Seed { get; private set; } = 20261219UL;

    /// <summary>Automatic exit time in seconds; 0 runs until the window closes. The window of a timed run is hidden unless <see cref="Show"/> is set.</summary>
    public double Seconds { get; private set; }

    /// <summary>True to show the window of a timed run.</summary>
    public bool Show { get; private set; }

    /// <summary>Optional PNG or BMP path for a screenshot of the last frame.</summary>
    public string? Screenshot { get; private set; }

    /// <summary>Size of the window in pixels.</summary>
    public int Width { get; private set; } = 1280;

    /// <inheritdoc cref="Width"/>
    public int Height { get; private set; } = 720;

    /// <summary>Above 0: the window acts as a touch screen with this many pixels per dp, and the mouse is a finger. For layout checks on a computer.</summary>
    public float TouchDensity { get; private set; }

    /// <summary>True to drive the player with a scripted sequence of inputs.</summary>
    public bool Autoplay { get; private set; }

    /// <summary>Parses the arguments; returns false with a message on error.</summary>
    public static bool TryParse(string[] args, out DelveOptions options, out string? error)
    {
        options = new DelveOptions();
        error = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--autoplay")
            {
                options.Autoplay = true;
                continue;
            }

            if (arg == "--mute")
            {
                options.Mute = true;
                continue;
            }

            if (arg == "--show")
            {
                options.Show = true;
                continue;
            }

            if (arg != "--save" && arg != "--saves" && arg != "--pak" && arg != "--world" && arg != "--seed" && arg != "--seconds" && arg != "--screenshot" && arg != "--screen" && arg != "--at" && arg != "--size" && arg != "--touch")
            {
                error = "unknown argument '" + arg + "'";
                return false;
            }

            if (i + 1 >= args.Length)
            {
                error = arg + " needs a value";
                return false;
            }

            if (!options.Apply(arg, args[++i], out error))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseSide(ReadOnlySpan<char> text, out int side) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out side) && side is > 0 and <= MaxSide;

    private bool Apply(string name, string value, out string? error)
    {
        error = null;
        switch (name)
        {
            case "--save":
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = "--save needs a directory";
                    return false;
                }

                SaveDir = value;
                return true;
            case "--saves":
            case "--pak":
            case "--world":
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = name + " needs a value";
                    return false;
                }

                if (name == "--saves") SavesRoot = value;
                else if (name == "--pak") PakPath = value;
                else WorldName = value;
                return true;
            case "--seed":
                if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed))
                {
                    error = "--seed must be a non-negative integer";
                    return false;
                }

                Seed = seed;
                return true;
            case "--at":
                if (value != "heart")
                {
                    error = "--at must be heart";
                    return false;
                }

                StartAt = value;
                return true;
            case "--size":
                int cross = value.IndexOf('x');
                if (cross < 0 || !TryParseSide(value.AsSpan(0, cross), out int width) || !TryParseSide(value.AsSpan(cross + 1), out int height))
                {
                    error = "--size must be like 1280x720, at most 8192 each";
                    return false;
                }

                (Width, Height) = (width, height);
                return true;
            case "--touch":
                if (!float.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float density)
                    || !(density >= MinDensity && density <= MaxDensity))
                {
                    error = "--touch must be a number from 0.5 to 6";
                    return false;
                }

                TouchDensity = density;
                return true;
            case "--screen":
                if (value is not ("menu" or "pause" or "settings" or "inventory"))
                {
                    error = "--screen must be menu, pause, settings or inventory";
                    return false;
                }

                StartScreen = value;
                return true;
            case "--seconds":
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
                    || !(seconds > 0.0 && seconds <= MaxSeconds))
                {
                    error = "--seconds must be a number in (0, 86400]";
                    return false;
                }

                Seconds = seconds;
                return true;
            default:
                if (!value.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !value.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
                {
                    error = "--screenshot must be a .png or .bmp path";
                    return false;
                }

                Screenshot = value;
                return true;
        }
    }
}
