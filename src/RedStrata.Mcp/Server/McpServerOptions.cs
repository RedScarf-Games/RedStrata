using System;
using System.Collections.Generic;

namespace RedStrata.Mcp.Server;

/// <summary>Options for the MCP server. MCP is disabled unless <see cref="Enabled"/> is set by the host.</summary>
public sealed class McpServerOptions
{
    /// <summary>Master switch. Transports refuse to start while this is false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Name reported in serverInfo.</summary>
    public string ServerName { get; set; } = "redstrata";

    /// <summary>Version reported in serverInfo.</summary>
    public string ServerVersion { get; set; } = "0.1.0";

    /// <summary>Maximum size of one inbound message in bytes (UTF-16 units on stdio). Oversized messages are rejected.</summary>
    public int MaxMessageBytes { get; set; } = 1 << 20;

    /// <summary>How long a host-thread tool may wait for <see cref="McpServer.PumpHostThread"/> before an error result is returned.</summary>
    public TimeSpan HostThreadTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Per-request time limit for the HTTP transport.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>HTTP transport settings.</summary>
    public McpHttpOptions Http { get; } = new();
}

/// <summary>Settings for the Streamable HTTP transport.</summary>
public sealed class McpHttpOptions
{
    /// <summary>IP literal to bind. Defaults to loopback. A non-loopback address requires <see cref="BearerToken"/>.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>TCP port. Use 0 to let the OS pick one (read it from the transport's Port property).</summary>
    public int Port { get; set; } = 7420;

    /// <summary>Optional bearer token required on every request. Never logged.</summary>
    public string? BearerToken { get; set; }

    /// <summary>Extra origins accepted besides loopback origins, matched exactly.</summary>
    public List<string> AllowedOrigins { get; } = new();

    /// <summary>Maximum request body in bytes.</summary>
    public int MaxRequestBytes { get; set; } = 1 << 20;

    /// <summary>Maximum concurrently open sessions.</summary>
    public int MaxSessions { get; set; } = 64;
}
