using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;
using RedStrata.World;
using Sandbox.Game;

namespace Sandbox.Tests;

/// <summary>A Sandbox GameServer over a simulated network, with its clients.</summary>
public sealed class SandboxHarness : IDisposable
{
    /// <summary>Simulated server address.</summary>
    public static readonly NetAddress ServerAddress = NetAddress.Sim(2, 7000);

    private const int TickRate = 20;
    private readonly ISigningKey _key = EcdsaIdentityKey.Generate();
    private readonly List<SandboxClient> _clients = new(), _others = new();

    /// <summary>Simulated network shared by server and clients.</summary>
    public SimulatedNetwork Sim { get; } = new SimulatedNetwork();

    /// <summary>Server under test.</summary>
    public GameServer Server { get; }

    /// <summary>Materials shared by server and client worlds.</summary>
    public MaterialRegistry Materials { get; }

    /// <summary>Material of the stone floor.</summary>
    public MaterialId StoneMaterial { get; }

    /// <summary>Public key fingerprint pinned by clients.</summary>
    public byte[] Fingerprint => PinnedTrustStore.Fingerprint(BclCryptoProvider.Instance, _key.PublicKey);

    /// <summary>Creates a server with a fresh world, seeded with the floor.</summary>
    public SandboxHarness()
    {
        string root = SandboxRig.NewRoot();
        Materials = SandboxRig.CreateMaterials(out BlockStateId stone, out MaterialId stoneMaterial);
        StoneMaterial = stoneMaterial;
        SandboxRig.SeedFloor(root, Materials, stone);
        var options = new GameServerOptions
        {
            ViewRadiusChunks = 2,
            TickRate = TickRate,
            NetConfig = SandboxProtocol.CreateNetConfig(),
            HostedWorld = SandboxRig.HostedOptions(root, SandboxRig.CreateCodecs(), Materials),
            IdentityKey = _key,
            Crypto = BclCryptoProvider.Instance,
            LanDiscovery = false,
        };
        Server = new GameServer(options, Sim.CreateEndpoint(2, 7000), Sim, [new SandboxModule()], Logger.None);
    }

    /// <summary>Adds and connects a client on the simulated network.</summary>
    /// <param name="name">Name of the player.</param>
    /// <param name="port">Port of the client.</param>
    /// <param name="drive">False: the test makes the frames of the client itself.</param>
    public SandboxClient AddClient(string name, ushort port, bool drive = true)
    {
        var c = new SandboxClient(this, name, port);
        if (drive) _clients.Add(c);
        else _others.Add(c);
        return c;
    }

    /// <summary>Lets time pass. The server ticks when it is due, and the clients make a frame every 10 ms.</summary>
    public void Run(int milliseconds)
    {
        for (int i = 0; i < milliseconds; i++)
        {
            Sim.Advance(1);
            if (Sim.NowMs % (1000 / TickRate) == 0) Server.Step();
            if (Sim.NowMs % 10 != 0) continue;
            foreach (var c in _clients) c.Update();
        }
    }

    /// <summary>Runs until the player of the client can move, for at most 5 seconds.</summary>
    public bool Join(SandboxClient c)
    {
        for (int i = 0; i < 500 && !c.IsReady; i++) Run(10);
        return c.IsReady;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var c in _clients) c.Dispose();
        foreach (var c in _others) c.Dispose();
        Server.Shutdown();
        Server.Dispose();
        _key.Dispose();
    }
}
