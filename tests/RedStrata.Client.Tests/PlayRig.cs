using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Generation;

namespace RedStrata.Client.Tests;

/// <summary>A game server and its clients on a simulated link, all in one thread and without waiting. One turn is a millisecond.</summary>
internal sealed class PlayRig : IDisposable
{
    public static readonly NetAddress ServerAddress = NetAddress.Sim(2, 7000);

    private const ulong ProtocolId = 0x52535445_53540003UL;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "rs-client-" + Guid.NewGuid().ToString("N"));
    private readonly ISigningKey _key = EcdsaIdentityKey.Generate();
    private readonly List<Player> _players = new();
    private readonly MaterialRegistry _materials = new();
    private long _serverTicks;
    private ushort _nextPort = 4000;

    public PlayRig(int tickRate = 60, int viewRadius = 2, IDatagramSocket? socket = null, IClock? clock = null, int seed = 1, bool smooth = false,
        int maxNameBytes = GameServerOptions.DefaultMaxNameBytes, int intentsPerTick = 16, int maxPlayers = 16, int loginSeconds = 10)
    {
        Sim = new SimulatedNetwork(new SimulatedNetworkOptions { Seed = seed });
        TickRate = tickRate;
        Block = _materials.RegisterBlockState("test:stone",
            _materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision | MaterialFlags.Layered
                | (smooth ? MaterialFlags.Smooth : MaterialFlags.None)));
        _materials.Freeze();
        Module = new WalkModule { Block = Block };
        Directory.CreateDirectory(_root);
        Server = new GameServer(new GameServerOptions
        {
            Name = "walk",
            NetConfig = NetConfig,
            HostedWorld = new HostedWorldOptions(_root, new Hills(_materials), 77, WorldLayout.Standard, _materials)
            {
                Simulation = new SimulationOptions(TickRate: tickRate),
            },
            TickRate = tickRate,
            MaxNameBytes = maxNameBytes,
            IntentsPerTick = intentsPerTick,
            MaxPlayers = maxPlayers,
            LoginSeconds = loginSeconds,
            IdentityKey = _key,
            Crypto = BclCryptoProvider.Instance,
            LanDiscovery = false,
            AutosaveSeconds = 0,
            ViewRadiusChunks = viewRadius,
        }, socket ?? Sim.CreateEndpoint(2, 7000), clock ?? Sim, [Module], Logger.None);
    }

    public int TickRate { get; }

    public BlockStateId Block { get; }

    public SimulatedNetwork Sim { get; }

    public NetConfig NetConfig { get; } = new() { ProtocolId = ProtocolId };

    public WalkModule Module { get; }

    public GameServer Server { get; }

    /// <summary>The server makes no ticks while this is set.</summary>
    public bool ServerStands { get; set; }

    /// <summary>100 ms round trip, half of it each way.</summary>
    public void SetLink(int roundTripMs, double loss, int jitterMs)
    {
        Sim.Options.LatencyMs = roundTripMs / 2;
        Sim.Options.Loss = loss;
        Sim.Options.JitterMs = jitterMs;
    }

    public RemoteWorldOptions Options(string name, IClock? clock = null) =>
        new(ServerAddress, name, new PinnedTrustStore(BclCryptoProvider.Instance, ServerAddress,
                PinnedTrustStore.Fingerprint(BclCryptoProvider.Instance, _key.PublicKey)),
            WorldLayout.Standard, _materials, seed => GenerationGraph.Create(new Hills(_materials), seed, WorldLayout.Standard, _materials),
            WalkModule.CreateCodecs())
        {
            NetConfig = NetConfig,
            ViewRadius = 2,
            WorkerThreads = 1,
            PoseOf = static (entities, e) => entities.TryGet(e, out Walker w) ? new Pose(w.Position, w.Yaw) : null,
            Socket = Sim.CreateEndpoint(1, _nextPort++),
            Clock = clock ?? Sim,
        };

    /// <summary>Adds a client. <paramref name="speed"/> is how fast its clock runs.</summary>
    public Player Add(string name, double speed = 1, int frameMs = 7, Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? login = null)
    {
        var player = new Player(RemoteWorld.Connect(Options(name, new ScaledClock(Sim, speed)) with { Login = login }), frameMs);
        _players.Add(player);
        return player;
    }

    public void Run(int milliseconds, Action? afterEach = null)
    {
        for (int i = 0; i < milliseconds; i++)
        {
            Sim.Advance(1);
            if (Sim.NowMs * TickRate / 1000 > _serverTicks)
            {
                _serverTicks++;
                if (!ServerStands) Server.Step();
            }

            foreach (Player p in _players) p.Frame(Sim.NowMs);
            afterEach?.Invoke();
        }
    }

    public bool RunUntil(Func<bool> done, int limitMs)
    {
        for (int i = 0; i < limitMs && !done(); i++) Run(1);
        return done();
    }

    public void Dispose()
    {
        foreach (Player p in _players) p.World.Dispose();
        Server.Dispose();
        _key.Dispose();
        Directory.Delete(_root, true);
    }

    private sealed class ScaledClock(IClock clock, double speed) : IClock
    {
        public long NowMs => (long)(clock.NowMs * speed);
    }
}

/// <summary>A player at a client: frames, steps and what it holds down.</summary>
internal sealed class Player(RemoteWorld world, int frameMs)
{
    public RemoteWorld World { get; } = world;

    public PredictedBody<Walker, WalkInput>? Body { get; private set; }

    /// <summary>What is held down at a step, by the number of the step.</summary>
    public Func<int, WalkInput> Input { get; set; } = static _ => default;

    /// <summary>The game makes no frames while this is set.</summary>
    public bool Paused { get; set; }

    public int Steps { get; private set; }

    /// <summary>Called after each frame.</summary>
    public Action? AfterFrame { get; set; }

    /// <summary>Called after each snapshot with the length of the correction.</summary>
    public Action<double>? Corrected { get; set; }

    private long _snapshot;

    public void Frame(long now)
    {
        if (Paused || now % frameMs != 0) return;
        World.Update();
        if (Body is null && World.State == RemoteState.Playing)
        {
            Body = new PredictedBody<Walker, WalkInput>(World, new WalkRules(() => World.Collision));
            _snapshot = World.SnapshotTick;
        }

        if (Body is null) return;
        if (World.SnapshotTick != _snapshot)
        {
            _snapshot = World.SnapshotTick;
            Corrected?.Invoke(Body.LastCorrection);
        }

        for (int due = World.StepsDue(); due > 0; due--) Body.Step(Input(Steps++));
        AfterFrame?.Invoke();
    }
}
