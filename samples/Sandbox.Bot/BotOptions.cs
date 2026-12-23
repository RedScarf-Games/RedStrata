using System;
using System.Globalization;
using RedStrata.Net;
using RedStrata.Net.Discovery;

namespace Sandbox.Bot;

/// <summary>The command line of the bot.</summary>
/// <param name="Server">Address of the server; null: look for one on the local network.</param>
/// <param name="Fingerprint">32 bytes of the key of the server.</param>
public sealed record BotOptions(NetAddress? Server, byte[] Fingerprint, string Name, int Seconds, ulong Seed)
{
    /// <summary>Shown for <c>--help</c> and after a wrong command line.</summary>
    public const string Usage =
        "Usage: Sandbox.Bot (--connect address:port#fingerprint | --lan)\n" +
        "                   [--name <1-32 chars>] [--run-seconds N] [--seed N]\n" +
        "  --connect <server>      IP address (no host name), port and key of the server, as it prints them\n" +
        "  --lan                   Join the first server found on the local network\n" +
        "  --name <name>           Player name (default: bot)\n" +
        "  --run-seconds N         Run for N seconds, 1..3600 (default: 30)\n" +
        "  --seed N                Seed of the walk (default: 1)\n" +
        "Exit codes: 0 ok, 1 no server or connection lost, 2 usage error.";

    /// <summary>Reads the arguments.</summary>
    /// <exception cref="FormatException">They are wrong; the message says how.</exception>
    public static BotOptions Parse(ReadOnlySpan<string> args)
    {
        var options = new BotOptions(null, [], "bot", 30, 1);
        bool lan = false;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (name == "--lan")
            {
                lan = true;
                continue;
            }

            string value = ++i < args.Length ? args[i] : throw new FormatException(name + " is unknown or needs a value.");
            options = name switch
            {
                "--connect" => Connect(options, value),
                "--name" when value.Length is >= 1 and <= 32 => options with { Name = value },
                "--run-seconds" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 3600
                    => options with { Seconds = n },
                "--seed" when ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong n) => options with { Seed = n },
                _ => throw new FormatException($"Wrong option: {name} {value}."),
            };
        }

        if (lan != options.Server is null) throw new FormatException("Give either --connect or --lan.");
        return options;
    }

    private static BotOptions Connect(BotOptions options, string value)
    {
        if (!NetAddress.TryParse(value, LanDiscovery.DefaultGamePort, out NetAddress server, out byte[]? fingerprint))
            throw new FormatException("--connect needs address:port#fingerprint, with an IP address and 64 hex digits.");
        if (fingerprint is null)
            throw new FormatException("--connect needs #fingerprint after the address: the key of the server is always checked.");
        return options with { Server = server, Fingerprint = fingerprint };
    }
}
