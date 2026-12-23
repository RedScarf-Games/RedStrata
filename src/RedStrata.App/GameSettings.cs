using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;

namespace RedStrata.App;

/// <summary>What a game decides about its window and loop. Invalid values throw when they are set.</summary>
public sealed record GameSettings
{
    private const int MaxSize = 16384;
    private const int MaxStepsPerSecond = 1000;

    /// <summary>Window title, also the category of the game's log lines.</summary>
    public string Title { get; init => field = value ?? throw new ArgumentNullException(nameof(Title)); } = "RedStrata";

    /// <summary>Client area width in pixels.</summary>
    public int Width { get; init => field = InRange(value, 1, MaxSize, nameof(Width)); } = 1280;

    /// <summary>Client area height in pixels.</summary>
    public int Height { get; init => field = InRange(value, 1, MaxSize, nameof(Height)); } = 720;

    public bool VSync { get; init; } = true;

    /// <summary>Default for <c>--save</c>. Relative to <see cref="RedStrata.Platform.GamePlatform.DataDirectory"/>.</summary>
    public string SaveDirectory { get; init => field = NotBlank(value, nameof(SaveDirectory)); } = "save";

    /// <summary>Rate of <see cref="GameApp.OnStep"/>. 0: it is never called.</summary>
    public int StepsPerSecond { get; init => field = InRange(value, 0, MaxStepsPerSecond, nameof(StepsPerSecond)); } = 60;

    /// <summary>Escape frees the mouse, and quits when the mouse is free already. False: Escape is an ordinary key for the game.</summary>
    public bool EscapeQuits { get; init; } = true;

    /// <summary>
    /// Options of the game itself for the command line, beside those of <see cref="LaunchOptions"/>. Names must differ. The game reads them from
    /// <see cref="GameApp.Launch"/>.
    /// </summary>
    public IReadOnlyList<LaunchOption> Options { get; init => field = Checked(value); } = [];

    /// <summary>
    /// On a touch device the game draws at most 24 frames per second while the device is severely hot, and <see cref="GameApp.Governor"/> gets
    /// the time of the frames. False: neither, the game cares for the device itself. Without a touch screen there is no difference.
    /// </summary>
    public bool SpareDevice { get; init; } = true;

    /// <summary>Null: <see cref="RedStrata.Platform.GamePlatform.Log"/>, or else <see cref="ConsoleLogSink"/>.</summary>
    public ILogSink? LogSink { get; init; }

    /// <summary>
    /// Folder for the log file "game.log" and for crash reports, relative to <see cref="RedStrata.Platform.GamePlatform.DataDirectory"/>. Empty: neither
    /// is written. With an own <see cref="LogSink"/> there is no log file, only the reports.
    /// </summary>
    public string LogDirectory { get; init => field = value ?? throw new ArgumentNullException(nameof(LogDirectory)); } = "logs";

    internal static string NotBlank(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name} must not be blank.", name) : value;

    private static LaunchOption[] Checked(IReadOnlyList<LaunchOption> options)
    {
        ArgumentNullException.ThrowIfNull(options, nameof(Options));
        LaunchOption[] copy = [.. options];
        var names = new HashSet<string>();
        foreach (LaunchOption option in copy)
        {
            ArgumentNullException.ThrowIfNull(option, nameof(Options));
            if (LaunchOptions.IsBuiltIn(option.Name) || !names.Add(option.Name))
            {
                throw new ArgumentException($"There is already an option {option.Name}.", nameof(Options));
            }
        }

        return copy;
    }

    private static int InRange(int value, int min, int max, string name) =>
        value >= min && value <= max ? value : throw new ArgumentOutOfRangeException(name, value, $"{name} must be {min} to {max}.");
}
