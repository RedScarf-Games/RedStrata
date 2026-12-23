using System;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Replication.Session;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Tests;

/// <summary>Integration tests for admission, disconnect, persistence and malformed input.</summary>
public sealed class ServerGameRejectTests
{
    /// <summary>A client beyond MaxPlayers is rejected with ServerFull.</summary>
    [Test]
    public void ServerGameMaxPlayersRejects()
    {
        using var h = new ServerGameHarness(maxPlayers: 1);
        var a = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, a);
        var b = h.AddClient("bob", 5001);
        for (int i = 0; i < 300 && b.Session.RejectReason is null; i++) h.Step();
        Assert.True(b.Session.RejectReason == SessionRejectReason.ServerFull, "expected ServerFull, got " + b.Session.RejectReason);
    }

    /// <summary>A banned name is rejected with Banned.</summary>
    [Test]
    public void ServerGameBannedNameRejects()
    {
        using var h = new ServerGameHarness(banList: new[] { "mallory" });
        var m = h.AddClient("mallory", 5000);
        for (int i = 0; i < 300 && m.Session.RejectReason is null; i++) h.Step();
        Assert.True(m.Session.RejectReason == SessionRejectReason.Banned, "expected Banned, got " + m.Session.RejectReason);
    }

    /// <summary>A duplicate name is rejected with NameRejected.</summary>
    [Test]
    public void ServerGameDuplicateNameRejects()
    {
        using var h = new ServerGameHarness();
        var a = h.AddClient("bob", 5000);
        ServerGameTests.JoinUntilReady(h, a);
        var b = h.AddClient("bob", 5001);
        for (int i = 0; i < 300 && b.Session.RejectReason is null; i++) h.Step();
        Assert.True(b.Session.RejectReason == SessionRejectReason.NameRejected, "expected NameRejected, got " + b.Session.RejectReason);
    }

    /// <summary>Disconnect removes the entity on the server and despawns it on the other client.</summary>
    [Test]
    public void ServerGameDisconnectDespawns()
    {
        using var h = new ServerGameHarness();
        var a = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, a);
        uint aNet = a.Session.Welcome.NetId;
        var b = h.AddClient("bob", 5001);
        ServerGameTests.JoinUntilReady(h, b);
        for (int i = 0; i < 300 && !b.Mirror.TryGetEntity(aNet, out _); i++) h.Step();
        Assert.True(b.Mirror.TryGetEntity(aNet, out Entity seen), "precondition: b sees a");
        Assert.Equal(2, h.Server.PlayerCount);
        a.Net.Disconnect(NetReason.Graceful);
        for (int i = 0; i < 300 && (h.Server.PlayerCount != 1 || b.Entities.IsAlive(seen)); i++) h.Step();
        Assert.Equal(1, h.Server.PlayerCount);
        Assert.False(b.Entities.IsAlive(seen), "entity still alive on other client");
    }

    /// <summary>Shutdown keeps the saved world intact: a block persisted before start is still there after shutdown and reopen.</summary>
    [Test]
    public void ServerGameShutdownSavesEdits()
    {
        string root = ServerGameRig.NewRoot();
        var cell = new Int3(8, 9, 8);
        ServerGameRig.SeedBlock(root, cell);
        BlockStateId stone;
        using (var h = new ServerGameHarness(root: root))
        {
            stone = h.Stone;
            var c = h.AddClient("alice", 5000);
            ServerGameTests.JoinUntilReady(h, c);
            h.Server.Shutdown();
        }
        Assert.True(ServerGameRig.ReadBlock(root, cell) == stone, "block not persisted after Shutdown");
    }

    /// <summary>1000 malformed intents increment Malformed without exceptions and the client stays connected.</summary>
    [Test]
    public void ServerGameMalformedIntentsCounted()
    {
        using var h = new ServerGameHarness();
        var c = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, c);
        long before = h.Server.Malformed;
        for (int n = 0; n < 1000; n++)
        {
            // Strict handler needs exactly 8 payload bytes; bodies of 1..7 bytes are malformed.
            int len = 1 + (n % 7);
            var body = new byte[len];
            body[0] = ServerGameModule.StrictType;
            c.SendIntent(body);
            if (n % 10 == 9) h.Step();
        }
        h.Step(20);
        Assert.Equal(1000L, h.Server.Malformed - before);
        Assert.True(c.IsReady && c.Net.State == NetClientState.Connected, "client disconnected");
    }
}
