using System;
using System.IO;
using System.Text;
using RedStrata.Core.Diagnostics;

namespace RedStrata.Platform.Android;

/// <summary>
/// Sends the console output of a game to <c>logs/stdout.log</c> of the data directory, a file of bounded size, because logcat is off on some
/// devices.
/// </summary>
public static class ConsoleFile
{
    private const long MaxBytes = 256 * 1024;

    /// <summary>Runs the game and returns its exit code.</summary>
    public static int Run(GamePlatform platform, Func<int> game)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(game);
        var file = new FileLogSink(Path.Combine(platform.DataDirectory, "logs", "stdout.log"), LogLevel.Info, MaxBytes);
        using var output = new LineWriter(file);
        TextWriter console = Console.Out;
        Console.SetOut(TextWriter.Synchronized(output));
        try
        {
            return game();
        }
        finally
        {
            Console.SetOut(console);
        }
    }

    private sealed class LineWriter(ILogSink sink) : TextWriter
    {
        private const int MaxLine = 4096;

        private readonly StringBuilder _line = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n')
            {
                sink.Write(LogLevel.Info, "Console", _line.ToString().TrimEnd('\r'), null);
                _line.Clear();
            }
            else if (_line.Length < MaxLine)
            {
                _line.Append(value);
            }
        }
    }
}
