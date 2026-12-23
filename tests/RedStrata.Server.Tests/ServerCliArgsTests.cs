using System;
using RedStrata.Server.Cli;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>Checks the rs-server command-line parser.</summary>
public sealed class ServerCliArgsTests
{
    /// <summary>An unknown flag is rejected with a usage error.</summary>
    [Test]
    public void ServerCliArgsRejectsUnknownFlag()
    {
        var ex = Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--bogus" }));
        Assert.True(ex.Message.Contains("--bogus"), "message should name the bad argument");
    }

    /// <summary>A value option without a value is rejected.</summary>
    [Test]
    public void ServerCliArgsRejectsMissingValue()
    {
        Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--config" }));
        Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--config", "--mcp-stdio" }));
    }

    /// <summary>--create-config takes the target path.</summary>
    [Test]
    public void ServerCliArgsParsesCreateConfig()
    {
        ServerArgs.CliOptions o = ServerArgs.Parse(new[] { "--create-config", "server.json" });
        Assert.Equal("server.json", o.CreatePath);
        Assert.Null(o.ConfigPath);
    }

    /// <summary>--mcp-stdio is a flag with no value.</summary>
    [Test]
    public void ServerCliArgsParsesMcpStdio()
    {
        ServerArgs.CliOptions o = ServerArgs.Parse(new[] { "--mcp-stdio" });
        Assert.True(o.McpStdio, "McpStdio should be set");
        Assert.True(!o.ShowHelp, "help should not be set");
    }

    /// <summary>--run-seconds accepts 1 through the maximum and rejects values outside it.</summary>
    [Test]
    public void ServerCliArgsValidatesRunSeconds()
    {
        Assert.Equal(8, ServerArgs.Parse(new[] { "--run-seconds", "8" }).RunSeconds!.Value);
        Assert.Equal(ServerArgs.MaxRunSeconds, ServerArgs.Parse(new[] { "--run-seconds", ServerArgs.MaxRunSeconds.ToString() }).RunSeconds!.Value);
        Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--run-seconds", "0" }));
        Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--run-seconds", "-3" }));
        Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--run-seconds", "abc" }));
        Assert.Throws<ServerArgs.UsageException>(() => ServerArgs.Parse(new[] { "--run-seconds", (ServerArgs.MaxRunSeconds + 1).ToString() }));
    }
}
