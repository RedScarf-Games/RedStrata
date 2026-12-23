using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.World;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;

namespace RedStrata.Server.Tests;

/// <summary>A GameServer over a simulated network with a test module, plus its clients.</summary>
internal sealed class ServerGameHarness : IDisposable
{
    /// <summary>Simulated server address.</summary>
    public static readonly NetAddress ServerAddress = NetAddress.Sim(2, 7000);

    private readonly ICryptoProvider _crypto = BclCryptoProvider.Instance;
    private readonly ISigningKey _key;
    private readonly NetConfig _netConfig;
    private readonly string _root;
    private readonly List<ServerGameClient> _clients = new List<ServerGameClient>();
    private bool _disposed;

    /// <summary>Simulated network shared by server and clients.</summary>
    public SimulatedNetwork Sim { get; } = new SimulatedNetwork();

    /// <summary>Test module that records intents and spawns.</summary>
    public ServerGameModule Module { get; } = new ServerGameModule();

    /// <summary>Server under test.</summary>
    public GameServer Server { get; }

    /// <summary>Hosted world root directory.</summary>
    public string Root => _root;

    /// <summary>Connected or created clients, in creation order.</summary>
    public IReadOnlyList<ServerGameClient> Clients => _clients;

    /// <summary>Materials used by all worlds in this harness.</summary>
    public MaterialRegistry Materials { get; }

    /// <summary>Stone material state id.</summary>
    public BlockStateId Stone { get; }

    /// <summary>Creates a server with the given options and starts nothing else.</summary>
    /// <param name="maxPlayers">Player limit.</param>
    /// <param name="banList">Banned names.</param>
    /// <param name="root">Existing root to reuse, or null for a fresh one.</param>
    /// <param name="world">Complete world options that replace <paramref name="root"/> and the empty test world.</param>
    /// <param name="autosaveSeconds">Seconds between autosaves.</param>
    /// <param name="log">Receives the log of the server.</param>
    /// <param name="viewRadius">Chunks streamed around a player.</param>
    /// <param name="tickRate">Tick rate of the server; null takes that of the world.</param>
    public ServerGameHarness(int maxPlayers = 16, IReadOnlyList<string>? banList = null, string? root = null, IGameModule[]? extraModules = null, Action<GameServer>? afterStep = null, bool layoutRegions = false,
        HostedWorldOptions? world = null, int autosaveSeconds = 300, ILogSink? log = null, int viewRadius = 8, int? tickRate = null, int nearestK = 32, double interestRadius = 128)
    {
        _root = world?.Root ?? root ?? ServerGameRig.NewRoot();
        MaterialRegistry testMaterials = ServerGameRig.CreateMaterials(out BlockStateId stone);
        Materials = world?.Materials ?? testMaterials;
        Stone = stone;
        _key = EcdsaIdentityKey.Generate();
        _netConfig = new NetConfig { ProtocolId = ServerGameRig.ProtocolId, MaxConnections = 16 };
        HostedWorldOptions hosted = world ?? ServerGameRig.HostedOptions(_root, ServerGameRig.CreateCodecs(), Materials, layoutRegions);
        var opts = new GameServerOptions
        {
            Name = "servergame",
            MaxPlayers = maxPlayers,
            NetConfig = _netConfig,
            HostedWorld = hosted,
            TickRate = tickRate ?? hosted.Simulation.TickRate,
            IdentityKey = _key,
            Crypto = _crypto,
            LanDiscovery = false,
            ContentHash = 0,
            BanList = banList ?? Array.Empty<string>(),
            AfterStep = afterStep,
            AutosaveSeconds = autosaveSeconds,
            ViewRadiusChunks = viewRadius,
            NearestK = nearestK,
            InterestRadius = interestRadius,
        };
        var modules = new List<IGameModule> { Module };
        if (extraModules != null) modules.AddRange(extraModules);
        Server = new GameServer(opts, Sim.CreateEndpoint(2, 7000), Sim, modules,
            new Logger(log ?? new ServerGameNullSink(), "servergame"));
    }

    /// <summary>Fingerprint pinned by clients.</summary>
    public byte[] Fingerprint => PinnedTrustStore.Fingerprint(_crypto, _key.PublicKey);

    /// <summary>Crypto provider shared with clients.</summary>
    public ICryptoProvider Crypto => _crypto;

    /// <summary>Net configuration shared with clients.</summary>
    public NetConfig NetConfig => _netConfig;

    /// <summary>Creates a client that has not yet connected.</summary>
    /// <param name="name">Player name sent in the hello.</param>
    /// <param name="port">Client port on the simulated network.</param>
    /// <param name="acceptRadius">Chunks around the player that the client takes.</param>
    public ServerGameClient AddClient(string name, ushort port, int acceptRadius = 4)
    {
        var c = new ServerGameClient(this, name, port, acceptRadius);
        _clients.Add(c);
        return c;
    }

    /// <summary>Advances time by 10 ms per step, running server and client updates.</summary>
    /// <param name="steps">Number of 10 ms steps.</param>
    public void Step(int steps = 1)
    {
        for (int i = 0; i < steps; i++)
        {
            Sim.Advance(10);
            Server.Step();
            foreach (var c in _clients) c.Update();
        }
    }

    /// <summary>Shuts the server down and releases clients.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Server.Shutdown();
        Server.Dispose();
        _key.Dispose();
    }
}
