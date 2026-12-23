using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Assets;
using RedStrata.Client;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server;
using Terraces.Server;

namespace Terraces.Tests;

/// <summary>A server and its clients in one thread on a simulated network: 100 ms there and back, one of 20 packets is lost.</summary>
internal sealed class TestServer : IDisposable
{
    private static readonly NetAddress Address = NetAddress.Sim(2, 7000);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "terraces-tests", Guid.NewGuid().ToString("N"));
    private readonly SimulatedNetwork _network = new(new SimulatedNetworkOptions { Seed = 5, LatencyMs = 50, JitterMs = 5, Loss = 0.05 });
    private readonly ISigningKey _key = EcdsaIdentityKey.Generate();
    private readonly List<TestPlayer> _players = [];
    private readonly AssetPack _pack = TestLand.OpenPack();
    private readonly IDatagramSocket _socket;
    private readonly bool _smooth;
    private ushort _nextPort = 4000;

    public TestServer(bool smooth = false)
    {
        _smooth = smooth;
        Directory.CreateDirectory(_directory);
        _socket = _network.CreateEndpoint(2, 7000);
        Open();
    }

    public GameServer Server { get; private set; } = null!;

    public VillageModule Module { get; private set; } = null!;

    public Village Village => Module.Village;

    /// <summary>Adds a player and waits until they are in the world.</summary>
    public TestPlayer Join(string name)
    {
        TestPlayer player = TryJoin(name, _smooth);
        if (player.Village.World.State != RemoteState.Playing) throw new InvalidOperationException($"{name} did not get into the world: {player.Village.World.State}.");
        player.Focus = player.Village.Self.Position;
        return player;
    }

    /// <summary>Lets somebody try to come in, until they are in the world or have been refused.</summary>
    public TestPlayer TryJoin(string name, bool smooth)
    {
        var options = RemoteVillage.Options(Address, PinnedTrustStore.Fingerprint(BclCryptoProvider.Instance, _key.PublicKey), name, smooth, out Land land) with
        {
            ViewRadius = 3,
            WorkerThreads = 1,
            Socket = _network.CreateEndpoint(1, _nextPort++),
            Clock = _network,
        };
        var player = new TestPlayer(new RemoteVillage(options, land, _pack));
        _players.Add(player);
        for (int i = 0; i < 100 && player.Village.World.State is not (RemoteState.Playing or RemoteState.Closed); i++) Run(0.1);
        return player;
    }

    public void Leave(TestPlayer player)
    {
        _players.Remove(player);
        player.Village.Dispose();
        Run(0.5);
    }

    /// <summary>Lets time pass. The server makes 20 steps in a second and each client 100 frames.</summary>
    public void Run(double seconds)
    {
        for (int i = 0; i < seconds * 1000; i++)
        {
            _network.Advance(1);
            if (_network.NowMs % (1000 / Land.StepsPerSecond) == 0) Server.Step();
            if (_network.NowMs % 10 != 0) continue;
            foreach (TestPlayer player in _players) player.Frame();
        }
    }

    /// <summary>Ends the server and starts it again with the saved world. The players are gone.</summary>
    public void Restart()
    {
        foreach (TestPlayer player in _players) player.Village.Dispose();
        _players.Clear();
        Server.Dispose();
        Open();
    }

    public void Dispose()
    {
        foreach (TestPlayer player in _players) player.Village.Dispose();
        Server.Dispose();
        _pack.Dispose();
        _key.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private void Open()
    {
        GameServerOptions options = VillageModule.Options(_directory, _key, _smooth, out Land land);
        Module = new VillageModule(land, _pack);
        Server = new GameServer(options, _socket, _network, [Module], Logger.None);
    }
}

/// <summary>A client without a window.</summary>
internal sealed class TestPlayer(RemoteVillage village)
{
    public RemoteVillage Village { get; } = village;

    /// <summary>Where the player looks.</summary>
    public Double3? Focus { get; set; }

    public void Frame() => Village.Update(Focus);

    /// <summary>One whole stroke.</summary>
    public void Stroke(Tool tool, int x, int z, int toX, int toZ, int size)
    {
        Village.Begin(tool, x, z, size);
        Village.MoveTo(toX, toZ);
        Village.End();
    }

    /// <summary>Puts up a building as the pointer does. The client sees where it is allowed.</summary>
    public Refusal Build(int kind, int x, int z, int turns)
    {
        Refusal refusal = Village.Plan(kind, x, z, turns, out Building plan);
        if (refusal == Refusal.None) Village.Build(plan);
        return refusal;
    }

    public void Send(Order order)
    {
        using var body = new RedStrata.Core.Serialization.ByteWriter();
        order.Write(body);
        Village.World.Send(Order.Intent, body.WrittenSpan);
    }
}
