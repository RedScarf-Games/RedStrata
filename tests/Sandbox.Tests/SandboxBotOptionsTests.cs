using System;
using RedStrata.Testing;
using Sandbox.Bot;

namespace Sandbox.Tests;

/// <summary>The command line of the bot.</summary>
public static class SandboxBotOptionsTests
{
    private static readonly string Fingerprint = new('a', 64);

    /// <summary>One text holds address, port and fingerprint; without a port it is the default one.</summary>
    [Test]
    public static void ConnectText()
    {
        BotOptions options = BotOptions.Parse(["--connect", "127.0.0.1:4000#" + Fingerprint]);
        Assert.Equal("127.0.0.1:4000", options.Server.ToString());
        Assert.Equal(32, options.Fingerprint.Length);
        Assert.Equal((ushort)27500, BotOptions.Parse(["--connect", "127.0.0.1#" + Fingerprint]).Server!.Value.Port);
    }

    /// <summary>A server is never joined without its fingerprint, and wrong command lines are refused.</summary>
    [Test]
    public static void Refusals()
    {
        FormatException e = Assert.Throws<FormatException>(() => BotOptions.Parse(["--connect", "127.0.0.1:4000"]));
        Assert.True(e.Message.Contains("fingerprint", StringComparison.Ordinal), e.Message);
        Assert.Throws<FormatException>(() => BotOptions.Parse(["--connect", "127.0.0.1:4000#abc"]));
        Assert.Throws<FormatException>(() => BotOptions.Parse(["--connect", "localhost:4000#" + Fingerprint]));
        Assert.Throws<FormatException>(() => BotOptions.Parse(["--lan", "--connect", "127.0.0.1#" + Fingerprint]));
        Assert.Throws<FormatException>(() => BotOptions.Parse(["--lan", "--fingerprint", Fingerprint]));
        Assert.Throws<FormatException>(() => BotOptions.Parse([]));
    }
}
