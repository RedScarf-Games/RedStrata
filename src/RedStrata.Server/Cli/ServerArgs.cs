using System;
using System.Globalization;

namespace RedStrata.Server.Cli;

/// <summary>Command-line parsing for the dedicated server host. Has no side effects.</summary>
public static class ServerArgs
{
    /// <summary>Largest accepted --run-seconds value (one day).</summary>
    public const int MaxRunSeconds = 86_400;

    /// <summary>Parses arguments without side effects. Throws <see cref="UsageException"/> on bad input.</summary>
    /// <param name="args">Raw command line arguments.</param>
    /// <returns>The parsed options.</returns>
    public static CliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    o.ShowHelp = true;
                    break;
                case "--config":
                    o.ConfigPath = ReadValue(args, ref i, arg);
                    break;
                case "--create-config":
                    o.CreatePath = ReadValue(args, ref i, arg);
                    break;
                case "--mcp-stdio":
                    o.McpStdio = true;
                    break;
                case "--run-seconds":
                    string text = ReadValue(args, ref i, arg);
                    if (!int.TryParse(text, NumberStyles.None,
                            CultureInfo.InvariantCulture, out int seconds)
                        || seconds < 1 || seconds > MaxRunSeconds)
                    {
                        throw new UsageException($"option '{arg}' needs a value from 1 to {MaxRunSeconds}");
                    }
                    o.RunSeconds = seconds;
                    break;
                default:
                    throw new UsageException($"unknown argument '{arg}'");
            }
        }
        return o;
    }

    private static string ReadValue(string[] args, ref int i, string option)
    {
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new UsageException($"option '{option}' requires a value");
        }
        i++;
        return args[i];
    }

    /// <summary>Parsed command line.</summary>
    public sealed class CliOptions
    {
        /// <summary>Whether help was requested.</summary>
        public bool ShowHelp { get; set; }
        /// <summary>Config file to load, or null for defaults.</summary>
        public string? ConfigPath { get; set; }
        /// <summary>Path to write a default config to, or null.</summary>
        public string? CreatePath { get; set; }
        /// <summary>Whether MCP should be served over stdio.</summary>
        public bool McpStdio { get; set; }
        /// <summary>Test-only run duration; null runs until Ctrl+C.</summary>
        public int? RunSeconds { get; set; }
    }

    /// <summary>Argument error that prints usage.</summary>
    public sealed class UsageException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public UsageException(string message) : base(message) { }
    }
}
