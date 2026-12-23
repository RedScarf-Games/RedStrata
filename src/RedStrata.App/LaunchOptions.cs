using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RedStrata.App;

/// <summary>What one start of the game decides, usually from the command line.</summary>
public sealed record LaunchOptions
{
    private const string BuiltIn = "Options: [--save <dir>] [--seconds <1..3600>] [--screenshot <file.png|file.bmp>] [--show]";

    /// <summary>The options of the game that were given, each once. Never changed in place, because copies of the record share it.</summary>
    private (string Name, string Value)[] Own { get; init; } = [];

    /// <summary>Directory of the saved world. Must not be blank.</summary>
    public required string SaveDirectory { get; init => field = GameSettings.NotBlank(value, nameof(SaveDirectory)); }

    /// <summary>Above 0: an unattended run of that length, without input. Its window is hidden unless <see cref="Show"/> is set.</summary>
    public double Seconds
    {
        get;
        init => field = value >= 0 && double.IsFinite(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Seconds), value, "Seconds must be 0 or more.");
    }

    /// <summary>A .png or .bmp file with the last frame, written when the run ends. Null: none.</summary>
    public string? ScreenshotPath { get; init => field = value is null ? null : Screenshot.CheckPath(value, nameof(ScreenshotPath)); }

    /// <summary>Shows the window of an unattended run. A run with a player always has a visible window.</summary>
    public bool Show { get; init; }

    /// <summary>The option of the game was given.</summary>
    public bool Has(LaunchOption option) => Find(option) >= 0;

    /// <summary>The value of an option of the game, or null if it was not given. An option without a value has an empty one.</summary>
    public string? ValueOf(LaunchOption option) => Find(option) is >= 0 and int at ? Own[at].Value : null;

    /// <summary>A copy in which an option of the game is given, for a start from code.</summary>
    /// <param name="option">One of <see cref="GameSettings.Options"/>.</param>
    /// <param name="value">Not blank if the option has a value, and empty if it has none.</param>
    public LaunchOptions With(LaunchOption option, string value = "")
    {
        int at = Find(option);
        ArgumentNullException.ThrowIfNull(value);
        if (option.Value is null ? value.Length > 0 : string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(option.Value is null ? $"{option.Name} has no value." : $"{option.Name} needs a value.", nameof(value));
        }

        (string, string)[] own = at >= 0 ? [.. Own] : [.. Own, default];
        own[at >= 0 ? at : ^1] = (option.Name, value);
        return this with { Own = own };
    }

    /// <summary>
    /// Reads <c>--save dir</c>, <c>--seconds 1..3600</c>, <c>--screenshot file.png</c> or <c>file.bmp</c>, <c>--show</c> and
    /// <see cref="GameSettings.Options"/>. Anything else is an error. The last one wins when an option is repeated. A value cannot begin with two
    /// hyphens. On an error <paramref name="options"/> holds the defaults.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<string> args, GameSettings settings, out LaunchOptions options, out string error)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var defaults = new LaunchOptions { SaveDirectory = settings.SaveDirectory };
        options = defaults;
        error = "";
        for (int i = 0; i < args.Length; i += 2)
        {
            string name = args[i];
            LaunchOption? own = Find(settings.Options, name);
            if (name == "--show" || own is { Value: null })
            {
                options = own is null ? options with { Show = true } : options.With(own);
                i--; // It has no value.
                continue;
            }

            if (own is null && name is not ("--save" or "--seconds" or "--screenshot"))
            {
                error = $"Unknown option '{name}'.";
            }
            else if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = $"{name} needs a value.";
            }
            else if (own is not null)
            {
                options = options.With(own, args[i + 1]);
            }
            else if (name == "--save")
            {
                options = options with { SaveDirectory = args[i + 1] };
            }
            else if (name == "--screenshot" && !Screenshot.IsSupported(args[i + 1]))
            {
                error = $"--screenshot needs a .png or .bmp file, not '{args[i + 1]}'.";
            }
            else if (name == "--screenshot")
            {
                options = options with { ScreenshotPath = args[i + 1] };
            }
            else if (double.TryParse(args[i + 1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) && seconds is >= 1 and <= 3600)
            {
                options = options with { Seconds = seconds };
            }
            else
            {
                error = $"--seconds must be 1 to 3600, not '{args[i + 1]}'.";
            }

            if (error.Length > 0)
            {
                options = defaults;
                return false;
            }
        }

        return true;
    }

    /// <summary>All options, and a line of help for each one of the game.</summary>
    internal static string Usage(GameSettings settings)
    {
        var text = new StringBuilder(BuiltIn);
        foreach (LaunchOption option in settings.Options)
        {
            text.Append($" [{option.Form}]");
        }

        foreach (LaunchOption option in settings.Options)
        {
            text.Append($"\n  {option.Form}: {option.Help}");
        }

        return text.ToString();
    }

    internal static bool IsBuiltIn(string name) => name is "--save" or "--seconds" or "--screenshot" or "--show";

    private static LaunchOption? Find(IReadOnlyList<LaunchOption> options, string name)
    {
        foreach (LaunchOption option in options)
        {
            if (option.Name == name)
            {
                return option;
            }
        }

        return null;
    }

    private int Find(LaunchOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        return Array.FindIndex(Own, own => own.Name == option.Name);
    }
}
