using System;
using System.Collections.Generic;

namespace RedStrata.Server.Config;

/// <summary>Validated dedicated-server configuration. Produced by <see cref="ServerConfigLoader"/>.</summary>
public sealed class ServerConfig
{
    /// <summary>Display name advertised to clients.</summary>
    public string Name { get; init; } = "RedStrata Server";

    /// <summary>Game UDP port.</summary>
    public int Port { get; init; } = 27500;

    /// <summary>Maximum simultaneous players (1..1024).</summary>
    public int MaxPlayers { get; init; } = 16;

    /// <summary>World save directory.</summary>
    public string WorldDir { get; init; } = "world";

    /// <summary>World seed; a string seed is hashed with <c>Hash64.Of</c>.</summary>
    public ulong Seed { get; init; }

    /// <summary>Terrain generator identifier.</summary>
    public string Generator { get; init; } = "redstrata:hills";

    /// <summary>Content pack directories, in load order.</summary>
    public IReadOnlyList<string> ContentPacks { get; init; } = Array.Empty<string>();

    /// <summary>Simulation ticks per second (1..120).</summary>
    public int TickRate { get; init; } = 20;

    /// <summary>Chunk radius sent to each client (2..32).</summary>
    public int ViewRadiusChunks { get; init; } = 8;

    /// <summary>Per-client entity replication budget in bytes.</summary>
    public long EntityBudgetBytes { get; init; } = 65536;

    /// <summary>LAN discovery settings.</summary>
    public LanDiscoveryConfig LanDiscovery { get; init; } = new();

    /// <summary>Autosave interval in seconds; 0 disables autosave.</summary>
    public int AutosaveSeconds { get; init; } = 300;

    /// <summary>Player names refused at login.</summary>
    public IReadOnlyList<string> BanList { get; init; } = Array.Empty<string>();

    /// <summary>Path of the server identity key file.</summary>
    public string IdentityKeyFile { get; init; } = "identity.key";

    /// <summary>Management (MCP) interface settings.</summary>
    public McpConfig Mcp { get; init; } = new();
}

/// <summary>LAN discovery responder settings.</summary>
public sealed class LanDiscoveryConfig
{
    /// <summary>Whether the server answers LAN discovery probes.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>UDP port for discovery probes.</summary>
    public int Port { get; init; } = 27501;
}

/// <summary>Management (MCP) interface settings.</summary>
public sealed class McpConfig
{
    /// <summary>Whether the MCP interface is started.</summary>
    public bool Enabled { get; init; }

    /// <summary>HTTP port for the MCP endpoint.</summary>
    public int HttpPort { get; init; } = 7420;

    /// <summary>When true the HTTP endpoint binds to loopback only.</summary>
    public bool LoopbackOnly { get; init; } = true;

    /// <summary>Explicit opt-in required to bind a non-loopback MCP endpoint.</summary>
    public bool AllowRemote { get; init; }

    /// <summary>Whether MCP is served over stdio.</summary>
    public bool Stdio { get; init; }
}
