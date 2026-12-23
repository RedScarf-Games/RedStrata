using System;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;

namespace RedStrata.Platform;

/// <summary>
/// Everything a game needs from the system it runs on. Each platform assembly makes one, so that the game itself names no platform.
/// </summary>
public sealed record GamePlatform
{
    private const int MaxWorkerThreads = 16;

    /// <summary>Short lower-case name, such as "windows" or "android".</summary>
    public required string Name
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("Name must not be blank.", nameof(Name)) : value;
    }

    /// <summary>The optional interfaces of the window tell what else it can do, for example <see cref="ITouchWindow"/>.</summary>
    public required Func<GameWindowOptions, IGameWindow> CreateWindow
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(CreateWindow));
    }

    /// <summary>
    /// Opens the sound output with the wished format; read the real one from <see cref="IAudioOutput.Format"/>. Returns null without a device.
    /// Null: the platform has no sound. The log gets the problems of the device, which happen on its own thread.
    /// </summary>
    public Func<AudioFormat, Logger, IAudioOutput?>? CreateAudio { get; init; }

    /// <summary>Null, or a null result: only the built-in font.</summary>
    public Func<IFontRasterizer?>? CreateFonts { get; init; }

    public IClipboard? Clipboard { get; init; }

    /// <summary>Read-only files shipped with the game. Paths are relative with '/', as in <see cref="ReadOnlyFolder"/>.</summary>
    public required IFileSystem Assets
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(Assets));
    }

    /// <summary>Root for saves, settings and logs, as a full path. Empty: paths are relative to the working directory.</summary>
    public string DataDirectory
    {
        get;
        init => field = string.IsNullOrEmpty(value) ? "" : Path.GetFullPath(value);
    } = "";

    /// <summary>Used unless the game sets its own sink. Null: standard error.</summary>
    public ILogSink? Log { get; init; }

    /// <summary>
    /// Shows a message to the player, title first, and returns when it was read. For errors that end the game. Null: the platform has no such
    /// message, or shows it itself.
    /// </summary>
    public Action<string, string>? ShowError { get; init; }

    /// <summary>Suggested number of job threads per world, at most 16. 0: the engine decides.</summary>
    public int WorkerThreads
    {
        get;
        init => field = value is >= 0 and <= MaxWorkerThreads
            ? value
            : throw new ArgumentOutOfRangeException(nameof(WorkerThreads), value, $"WorkerThreads must be 0 to {MaxWorkerThreads}.");
    }

    /// <summary>System and device for crash reports. Nothing that identifies the player.</summary>
    public string DeviceInfo { get; init; } = "";

    /// <summary>Joins <see cref="DataDirectory"/> and a relative path. A path with a root is returned as it is.</summary>
    public string DataPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return DataDirectory.Length == 0 ? path : Path.Combine(DataDirectory, path);
    }
}
