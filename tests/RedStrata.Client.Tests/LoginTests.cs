using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Replication.Session;
using RedStrata.Server;
using RedStrata.Testing;

namespace RedStrata.Client.Tests;

/// <summary>A game that decides itself who joins, and its messages to the players.</summary>
public sealed class LoginTests
{
    private const SessionRejectReason WrongKey = SessionRejectReason.FirstOfGame + 3;

    /// <summary>The game knows a player by a key, which signs the connection. The name does not matter.</summary>
    [Test]
    public void APlayerIsKnownByAKeyAndNotByTheName()
    {
        using var rig = new PlayRig();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var requests = new List<JoinRequest>();
        var ids = new List<ulong>();
        rig.Module.Context.AdmitPlayer = request =>
        {
            requests.Add(request);
            return key.VerifyData(request.Binding.Span, request.Login.Span, HashAlgorithmName.SHA256) ? JoinDecision.Accept(42, "Known") : JoinDecision.Refuse(WrongKey);
        };
        Func<PlayerJoin, Entity> spawn = rig.Module.Context.SpawnPlayer!;
        rig.Module.Context.SpawnPlayer = join =>
        {
            ids.Add(join.PlayerId);
            Assert.Equal("Known", join.Name);
            return spawn(join);
        };

        ReadOnlyMemory<byte> stolen = default;
        Player ann = rig.Add("ann", login: binding => stolen = key.SignData(binding.Span, HashAlgorithmName.SHA256));
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Playing, 5000), ann.World.CloseReason ?? "still joining");
        Assert.Equal(42ul, ids[0]);
        Assert.Equal(32, requests[0].Binding.Length);
        Assert.Equal(NetAddress.Sim(1, 4000), requests[0].Address);

        // A signature that was made for another connection is worth nothing.
        Player thief = rig.Add("Known", login: _ => stolen);
        Assert.True(rig.RunUntil(() => thief.World.State == RemoteState.Closed, 5000));
        Assert.Equal<SessionRejectReason?>(WrongKey, thief.World.Rejected);
        Assert.Equal(NetReason.Rejected, thief.World.CloseCode);
        Assert.False(requests[0].Binding.Span.SequenceEqual(requests[1].Binding.Span), "two connections share a binding");
        Assert.Equal(1, rig.Server.PlayerCount);

        // The same player twice.
        Player twin = rig.Add("other", login: binding => key.SignData(binding.Span, HashAlgorithmName.SHA256));
        Assert.True(rig.RunUntil(() => twin.World.State == RemoteState.Closed, 5000));
        Assert.Equal<SessionRejectReason?>(SessionRejectReason.NameRejected, twin.World.Rejected);
    }

    /// <summary>The stored state belongs to the id, so a player may come back with another name.</summary>
    [Test]
    public void TheStoredStateFollowsTheId()
    {
        using var rig = new PlayRig();
        rig.Module.Context.AdmitPlayer = request => JoinDecision.Accept(request.Login.Span[0]);
        Player ann = rig.Add("ann", login: _ => new byte[] { 1 });
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Playing, 5000));
        rig.Module.Context.Entities.Get<Walker>(rig.Module.Players[0]).X = 4.25;
        ann.World.Dispose();
        ann.Paused = true;
        Assert.True(rig.RunUntil(() => rig.Server.PlayerCount == 0, 2000));

        Player again = rig.Add("anna", login: _ => new byte[] { 1 });
        Player ann2 = rig.Add("ann", login: _ => new byte[] { 2 });
        Assert.True(rig.RunUntil(() => rig.Server.PlayerCount == 2, 5000));
        var at = new List<double>();
        for (int i = 1; i < 3; i++) at.Add(rig.Module.Context.Entities.Get<Walker>(rig.Module.Players[i]).X);
        Assert.Equal(1, at.FindAll(static x => Math.Abs(x - 4.25) < 0.01).Count);
    }

    /// <summary>An answer that nobody gave refuses, and a wrong new name is not let in.</summary>
    [Test]
    public void ADecisionRefusesUnlessItAccepts()
    {
        Assert.False(default(JoinDecision).Accepted);
        Assert.Equal(SessionRejectReason.LoginRefused, default(JoinDecision).Reason);
        Assert.Equal(SessionRejectReason.LoginRefused, JoinDecision.Refuse(SessionRejectReason.None).Reason);

        using var rig = new PlayRig();
        rig.Module.Context.AdmitPlayer = static _ => JoinDecision.Accept(1, "two\nlines");
        Player ann = rig.Add("ann");
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Closed, 5000));
        Assert.Equal<SessionRejectReason?>(SessionRejectReason.NameRejected, ann.World.Rejected);
        Assert.Equal(0, rig.Module.Players.Count);
    }

    /// <summary>Messages arrive once and in order over a bad link, the first ones from the moment of joining and large ones too.</summary>
    [Test]
    public void MessagesArriveInOrder()
    {
        using var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        var large = new byte[100_000];
        new Random(5).NextBytes(large);
        server.PlayerJoined += player =>
        {
            Assert.True(server.Send(player, 200, []));
            Assert.True(server.Send(player, 201, large));
        };
        rig.SetLink(100, 0.1, 10);
        Player ann = rig.Add("ann");
        var got = new List<(byte Type, byte[] Body)>();
        ann.World.MessageArrived += (type, body) => got.Add((type, body.ToArray()));
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Playing, 10_000));
        for (byte i = 0; i < 100; i++) Assert.True(server.Send(rig.Module.Players[0], i, [i, 7]));
        Assert.True(rig.RunUntil(() => got.Count == 102, 20_000), got.Count + " messages");
        rig.Run(1000);
        Assert.Equal(102, got.Count);
        Assert.Equal((byte)200, got[0].Type);
        Assert.Equal(0, got[0].Body.Length);
        Assert.True(got[1].Body.AsSpan().SequenceEqual(large), "the large one changed");
        for (int i = 0; i < 100; i++) Assert.True(got[i + 2].Type == i && got[i + 2].Body[0] == i, "message " + i);
    }

    /// <summary>What cannot be sent is said to the caller, and a full queue empties again.</summary>
    [Test]
    public void SendTellsWhenItDoesNotSend()
    {
        using var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        Assert.False(server.Send(default, 1, []));
        Player ann = rig.Add("ann");
        int got = 0;
        ann.World.MessageArrived += (_, _) => got++;
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Playing, 5000));
        Entity player = rig.Module.Players[0];
        Assert.Throws<ArgumentException>(() => server.Send(player, 1, new byte[server.MaxMessageBytes + 1]));
        int sent = 0;
        while (sent < 10_000 && server.Send(player, 1, [1])) sent++;
        Assert.InRange(sent, 200, 300);
        Assert.True(rig.RunUntil(() => got == sent, 5000));
        Assert.True(rig.RunUntil(() => server.Send(player, 1, [1]), 1000), "the queue stays full");

        bool? late = null;
        server.PlayerLeft += e => late = server.Send(e, 1, [1]);
        ann.World.Dispose();
        ann.Paused = true;
        Assert.True(rig.RunUntil(() => late is not null, 2000));
        Assert.Equal<bool?>(false, late);
    }

    /// <summary>A handler may leave the world, and one that cannot read a message ends the connection.</summary>
    [Test]
    public void AHandlerMayEndTheConnection()
    {
        using var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        server.PlayerJoined += player =>
        {
            server.Send(player, 1, [1]);
            server.Send(player, 2, [2]);
        };
        Player ann = rig.Add("ann");
        ann.World.MessageArrived += static (_, _) => throw new RedStrata.Core.Serialization.WireFormatException("bad");
        Player bob = rig.Add("bob");
        int got = 0;
        bob.World.MessageArrived += (_, _) =>
        {
            got++;
            bob.Paused = true;
            bob.World.Dispose();
        };
        rig.Run(2000);
        Assert.Equal(NetReason.ProtocolError, ann.World.CloseCode);
        Assert.Equal(1, got);
    }

    /// <summary>The limits of a server are those of its options.</summary>
    [Test]
    public void NamesAndIntentsHaveTheLimitsOfTheOptions()
    {
        string name = new('n', 100);
        using (var small = new PlayRig())
        {
            Player refused = small.Add(name);
            Assert.True(small.RunUntil(() => refused.World.State == RemoteState.Closed, 5000));
            Assert.Equal<SessionRejectReason?>(SessionRejectReason.NameRejected, refused.World.Rejected);
        }

        using var rig = new PlayRig(maxNameBytes: 100, intentsPerTick: 40);
        int taken = 0, most = 0;
        rig.Module.Context.OnIntent(9, (_, _) => taken++);
        Player ann = rig.Add(name);
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Playing, 5000));
        for (int i = 0; i < 100; i++) Assert.True(ann.World.Send(9, [1]));
        int before = 0;
        rig.Run(1000, () =>
        {
            most = Math.Max(most, taken - before);
            before = taken;
        });
        Assert.Equal(100, taken);
        Assert.Equal(40, most);
        Assert.Throws<ArgumentOutOfRangeException>(static () => new PlayRig(maxNameBytes: 129).Dispose());
        Assert.Throws<ArgumentOutOfRangeException>(static () => new PlayRig(intentsPerTick: 0).Dispose());
    }
}
