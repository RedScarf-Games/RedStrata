using System;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Net.Security;
using RedStrata.Physics.Bodies;
using RedStrata.Server.Config;
using RedStrata.Simulation;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>The server and its world run at one tick rate.</summary>
public static class ServerTickRateTests
{
    private const double Gravity = 9.81;

    /// <summary>A second of server ticks is a second for the world, whatever tickRate the config file sets.</summary>
    [Test]
    public static void ServerTickRateDoesNotChangeTheSpeedOfTheWorld()
    {
        Double3 slow = MoveForOneSecond(20);
        Double3 fast = MoveForOneSecond(60);
        Assert.Near(3, slow.X, 1e-9);
        Assert.Near(3, fast.X, 1e-9);

        // A step adds gravity first and moves then, so a fall of one second is g/2 plus half a step.
        Assert.Near(-Gravity / 2 * (1 + (1.0 / 20)), slow.Y, 1e-9);
        Assert.Near(-Gravity / 2 * (1 + (1.0 / 60)), fast.Y, 1e-9);
    }

    [Test]
    public static void ServerTickRateIsThatOfTheWorldUnlessSet()
    {
        Assert.Equal(20, Options(World()).TickRate);
        Assert.Equal(60, Options(World() with { Simulation = new SimulationOptions(60) }).TickRate);
    }

    [Test]
    public static void ServerTickRateThatDiffersFromTheWorldIsRefused()
    {
        foreach ((int server, int world) in new[] { (60, 20), (20, 60) })
        {
            HostedWorldOptions options = World() with { Simulation = new SimulationOptions(world) };
            ArgumentException error = Assert.Throws<ArgumentException>(() => new ServerGameHarness(world: options, tickRate: server));
            Assert.True(error.Message.Contains(server + " ticks") && error.Message.Contains("simulates " + world), error.Message);
        }
    }

    /// <summary>The transport settings that a game shares with its clients reach the server; the number of connections follows the file.</summary>
    [Test]
    public static void ServerOptionsTakeTheTransportSettingsOfTheGame()
    {
        using ISigningKey key = EcdsaIdentityKey.Generate();
        var config = new ServerConfig { MaxPlayers = 90 };
        var net = new Net.NetConfig
        {
            ProtocolId = 7, ProtocolVersion = 3, Mtu = 1000, MaxMessageSize = 1 << 18, TimeoutMs = 9000, MaxConnections = 5,
            Channels = [.. new Net.NetConfig().Channels, Net.ChannelKind.Unreliable],
        };
        Net.NetConfig made = ServerConfigOptions.ToOptions(config, World(), key, "", BclCryptoProvider.Instance, net, 0).NetConfig;
        Assert.Equal((7UL, 3u, 1000, 1 << 18, 9000, 90), (made.ProtocolId, made.ProtocolVersion, made.Mtu, made.MaxMessageSize, made.TimeoutMs, made.MaxConnections));
        Assert.SequenceEqual(net.Channels, made.Channels);
        Assert.Equal(5, net.MaxConnections);
        made = ServerConfigOptions.ToOptions(config, World(), key, "", BclCryptoProvider.Instance, 7UL, 0).NetConfig;
        Assert.Equal((7UL, 90), (made.ProtocolId, made.MaxConnections));
        Assert.Throws<ArgumentNullException>(() => ServerConfigOptions.ToOptions(config, World(), key, "", BclCryptoProvider.Instance, null!, 0));
    }

    /// <summary>How far a body thrown sideways gets on a server made from a config file with this tick rate.</summary>
    private static Double3 MoveForOneSecond(int tickRate)
    {
        using ISigningKey key = EcdsaIdentityKey.Generate();
        GameServerOptions options = ServerConfigOptions.ToOptions(new ServerConfig { TickRate = tickRate }, World(), key, "",
            BclCryptoProvider.Instance, ServerGameRig.ProtocolId, 0);
        using var h = new ServerGameHarness(world: options.HostedWorld, tickRate: options.TickRate);
        PhysicsWorld physics = h.Server.Context.World.Physics;
        var start = new Double3(8, 200, 8);
        BodyHandle body = physics.CreateBody(new BodyDesc { Position = start, LinearDamping = 0 });
        physics.SetVelocity(body, new Double3(3, 0, 0));
        h.Step(tickRate);
        return physics.GetPosition(body) - start;
    }

    private static HostedWorldOptions World() =>
        ServerGameRig.HostedOptions(ServerGameRig.NewRoot(), ServerGameRig.CreateCodecs(), ServerGameRig.CreateMaterials(out _));

    private static GameServerOptions Options(HostedWorldOptions world) => new()
    {
        NetConfig = new Net.NetConfig(),
        HostedWorld = world,
        IdentityKey = null!,
        Crypto = BclCryptoProvider.Instance,
    };
}
