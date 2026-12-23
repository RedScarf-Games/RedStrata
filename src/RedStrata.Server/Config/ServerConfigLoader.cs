using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using RedStrata.Core.IO;

namespace RedStrata.Server.Config;

/// <summary>Loads and validates <c>server.json</c>. Accepts comments and trailing commas; unknown keys are warnings.</summary>
public static class ServerConfigLoader
{
    /// <summary>Largest configuration file accepted, in bytes.</summary>
    public const long MaxFileBytes = 1024 * 1024;

    private const int MaxContentPacks = 64;
    private const int MaxBanList = 4096;
    private const int MaxNameLength = 64;
    private const int MaxPathLength = 512;

    /// <summary>
    /// Loads the configuration at <paramref name="path"/>. Diagnostics are appended to <paramref name="diags"/>.
    /// </summary>
    /// <returns>The configuration, or null when any error diagnostic was produced.</returns>
    public static ServerConfig? Load(IFileSystem fs, string path, List<ConfigDiagnostic> diags)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(diags);
        if (!fs.FileExists(path))
        {
            diags.Add(new ConfigDiagnostic(ConfigSeverity.Error, "$", "config file not found: " + path));
            return null;
        }
        long length = fs.GetLength(path);
        if (length > MaxFileBytes)
        {
            diags.Add(new ConfigDiagnostic(ConfigSeverity.Error, "$", "config file is " + length + " bytes; limit is " + MaxFileBytes));
            return null;
        }
        byte[] bytes = fs.ReadAllBytes(path);
        if (bytes.Length > MaxFileBytes)
        {
            diags.Add(new ConfigDiagnostic(ConfigSeverity.Error, "$", "config file exceeds " + MaxFileBytes + " bytes"));
            return null;
        }
        return Parse(bytes, diags);
    }

    /// <summary>Like <see cref="Load"/> but throws <see cref="ConfigException"/> when the configuration is invalid.</summary>
    public static ServerConfig LoadOrThrow(IFileSystem fs, string path, List<ConfigDiagnostic> diags)
    {
        ServerConfig? cfg = Load(fs, path, diags);
        if (cfg is null)
        {
            throw new ConfigException(diags);
        }
        return cfg;
    }

    /// <summary>Parses UTF-8 JSON bytes. Returns null when any error diagnostic is produced.</summary>
    public static ServerConfig? Parse(ReadOnlySpan<byte> utf8, List<ConfigDiagnostic> diags)
    {
        var options = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            MaxDepth = 16,
        };
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(utf8.ToArray(), options);
        }
        catch (JsonException ex)
        {
            diags.Add(new ConfigDiagnostic(ConfigSeverity.Error, "$", "malformed JSON: " + ex.Message));
            return null;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                diags.Add(new ConfigDiagnostic(ConfigSeverity.Error, "$", "expected a JSON object at the root"));
                return null;
            }
            int before = diags.Count;
            ServerConfig cfg = Build(doc.RootElement, diags);
            for (int i = before; i < diags.Count; i++)
            {
                if (diags[i].Severity == ConfigSeverity.Error)
                {
                    return null;
                }
            }
            return cfg;
        }
    }

    private static ServerConfig Build(JsonElement root, List<ConfigDiagnostic> diags)
    {
        var r = new ConfigReader();
        r.CheckKeys(root, "$", "name", "port", "maxPlayers", "worldDir", "seed", "generator", "contentPacks",
            "tickRate", "viewRadiusChunks", "entityBudgetBytes", "lanDiscovery", "autosaveSeconds", "banList",
            "identityKeyFile", "mcp");

        var d = new ServerConfig();
        string name = r.Str(root, "$", "name", MaxNameLength, d.Name);
        int port = r.Int(root, "$", "port", 1, 65535, d.Port);
        int maxPlayers = r.Int(root, "$", "maxPlayers", 1, 1024, d.MaxPlayers);
        string worldDir = r.Str(root, "$", "worldDir", MaxPathLength, d.WorldDir);
        ulong seed = r.Seed(root, "$", "seed", d.Seed);
        string generator = r.Str(root, "$", "generator", MaxNameLength, d.Generator);
        IReadOnlyList<string> packs = r.StrArray(root, "$", "contentPacks", MaxContentPacks, MaxPathLength);
        int tickRate = r.Int(root, "$", "tickRate", 1, 120, d.TickRate);
        int view = r.Int(root, "$", "viewRadiusChunks", 2, 32, d.ViewRadiusChunks);
        long budget = r.Long(root, "$", "entityBudgetBytes", 256, 65536, d.EntityBudgetBytes);
        int autosave = r.Int(root, "$", "autosaveSeconds", 0, 86400, d.AutosaveSeconds);
        IReadOnlyList<string> bans = r.StrArray(root, "$", "banList", MaxBanList, MaxNameLength);
        string identity = r.Str(root, "$", "identityKeyFile", MaxPathLength, d.IdentityKeyFile);

        LanDiscoveryConfig lan = d.LanDiscovery;
        JsonElement? lanObj = r.Object(root, "$", "lanDiscovery");
        if (lanObj is JsonElement l)
        {
            r.CheckKeys(l, "$.lanDiscovery", "enabled", "port");
            lan = new LanDiscoveryConfig
            {
                Enabled = r.Bool(l, "$.lanDiscovery", "enabled", lan.Enabled),
                Port = r.Int(l, "$.lanDiscovery", "port", 1, 65535, lan.Port),
            };
        }

        McpConfig mcp = BuildMcp(root, r);

        diags.AddRange(r.Diagnostics);
        return new ServerConfig
        {
            Name = name,
            Port = port,
            MaxPlayers = maxPlayers,
            WorldDir = worldDir,
            Seed = seed,
            Generator = generator,
            ContentPacks = packs,
            TickRate = tickRate,
            ViewRadiusChunks = view,
            EntityBudgetBytes = budget,
            LanDiscovery = lan,
            AutosaveSeconds = autosave,
            BanList = bans,
            IdentityKeyFile = identity,
            Mcp = mcp,
        };
    }

    private static McpConfig BuildMcp(JsonElement root, ConfigReader r)
    {
        var d = new McpConfig();
        JsonElement? obj = r.Object(root, "$", "mcp");
        if (obj is not JsonElement m)
        {
            return d;
        }
        const string p = "$.mcp";
        r.CheckKeys(m, p, "enabled", "httpPort", "loopbackOnly", "allowRemote", "stdio");
        var cfg = new McpConfig
        {
            Enabled = r.Bool(m, p, "enabled", d.Enabled),
            HttpPort = r.Int(m, p, "httpPort", 1, 65535, d.HttpPort),
            LoopbackOnly = r.Bool(m, p, "loopbackOnly", d.LoopbackOnly),
            AllowRemote = r.Bool(m, p, "allowRemote", d.AllowRemote),
            Stdio = r.Bool(m, p, "stdio", d.Stdio),
        };
        if (!cfg.LoopbackOnly)
        {
            if (!cfg.AllowRemote)
            {
                r.Error(ConfigReader.Child(p, "loopbackOnly"),
                    "remote MCP binding requires \"allowRemote\": true");
            }
            else
            {
                r.Warn(ConfigReader.Child(p, "loopbackOnly"),
                    "MCP endpoint is reachable from remote hosts; do not expose it without a firewall");
            }
        }
        return cfg;
    }

    /// <summary>Returns a commented default configuration file as UTF-8 bytes.</summary>
    public static byte[] DefaultText()
    {
        const string text = """
            {
              // Display name advertised to clients (1-64 characters).
              "name": "RedStrata Server",
              // Game UDP port (1-65535).
              "port": 27500,
              // Maximum simultaneous players (1-1024).
              "maxPlayers": 16,
              // Directory holding world saves.
              "worldDir": "world",
              // Integer seed, or a string that is hashed into one.
              "seed": "redstrata",
              // Terrain generator identifier.
              "generator": "redstrata:hills",
              // Content pack directories, loaded in order.
              "contentPacks": [],
              // Simulation ticks per second (1-120).
              "tickRate": 20,
              // Chunk radius sent to each client (2-32).
              "viewRadiusChunks": 8,
              // Per-client entity replication budget in bytes.
              "entityBudgetBytes": 65536,
              // LAN discovery responder.
              "lanDiscovery": { "enabled": true, "port": 27501 },
              // Autosave interval in seconds; 0 disables autosave.
              "autosaveSeconds": 300,
              // Player names refused at login.
              "banList": [],
              // Server identity key file, created on first start.
              "identityKeyFile": "identity.key",
              // Management (MCP) interface. Keep loopbackOnly unless you need remote access.
              "mcp": {
                "enabled": false,
                "httpPort": 7420,
                "loopbackOnly": true,
                "allowRemote": false,
                "stdio": false
              }
            }
            """;
        return Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal));
    }
}
