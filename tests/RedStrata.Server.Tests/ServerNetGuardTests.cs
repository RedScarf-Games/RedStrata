using System;
using RedStrata.Entities;
using RedStrata.Server;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>Module whose spawn hook throws for one player name, to exercise the server's per-connection guard.</summary>
internal sealed class ThrowingSpawnModule : IGameModule
{
    private readonly string _badName;

    /// <summary>Creates a module that makes the spawn hook throw for the given player name.</summary>
    public ThrowingSpawnModule(string badName) => _badName = badName;

    /// <summary>Wraps the spawn hook so that one client's join raises an exception.</summary>
    public void Register(GameServerContext ctx)
    {
        Func<PlayerJoin, Entity> previous = ctx.SpawnPlayer ?? throw new InvalidOperationException("no spawn hook registered");
        ctx.SpawnPlayer = join =>
        {
            if (join.Name == _badName) throw new InvalidOperationException("spawn failed for test client");
            return previous(join);
        };
    }
}

/// <summary>A misbehaving client must be dropped with a counted protocol error while the server and other clients carry on.</summary>
public sealed class ServerNetGuardTests
{
    /// <summary>A throwing admit hook drops only that client; a second client still joins and the server keeps stepping.</summary>
    [Test]
    public void ServerNetGuardIsolatesFailingClient()
    {
        using var h = new ServerGameHarness(extraModules: new IGameModule[] { new ThrowingSpawnModule("mallory") });
        ServerGameClient bad = h.AddClient("mallory", 5001);
        long before = h.Server.ProtocolErrors;

        h.Step(20);

        Assert.True(h.Server.ProtocolErrors > before, "ProtocolErrors did not increment");
        Assert.False(bad.IsReady, "failing client should never become ready");

        ulong tickAfterBad = h.Server.Tick;
        ServerGameClient good = h.AddClient("alice", 5002);
        ServerGameTests.JoinUntilReady(h, good);
        h.Step(5);
        Assert.True(h.Server.Tick > tickAfterBad, "server stopped stepping");
        Assert.True(good.Session.Welcome.NetId != 0, "second client did not receive an entity");
    }
}
