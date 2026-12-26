using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Replication.Session;
using RedStrata.Server;
using RedStrata.Testing;

namespace RedStrata.Client.Tests;

/// <summary>What a game decides about its players and its world while the server runs.</summary>
public sealed class SessionControlTests
{
    private const SessionRejectReason Cheated = SessionRejectReason.FirstOfGame + 1;

    /// <summary>A removed player gets the words that were sent before and the reason, and is saved like one who left.</summary>
    [Test]
    public void AKickedPlayerLearnsWhy()
    {
        using var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        int left = 0;
        server.PlayerLeft += _ => left++;
        Player ann = Join(rig, "ann");
        Player bob = Join(rig, "bob");
        var words = new List<byte>();
        ann.World.MessageArrived += (type, _) => words.Add(type);
        Entity entity = rig.Module.Players[0];
        server.Entities.Get<Walker>(entity).X = 4.25;

        Assert.True(server.Send(entity, 9, [1]));
        Assert.True(server.Kick(entity, Cheated));
        Assert.True(server.Kick(entity, Cheated), "asked twice before it happened");
        Assert.True(server.Entities.IsAlive(entity), "the player goes in the next step and not at once");
        rig.Run(20);
        Assert.False(server.Entities.IsAlive(entity));
        Assert.False(server.Kick(entity));
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Closed, 2000));
        Assert.Equal(NetReason.Kicked, ann.World.CloseCode);
        Assert.Equal<SessionRejectReason?>(Cheated, ann.World.Rejected);
        Assert.Equal(1, words.Count);
        rig.Run(3000);
        Assert.Equal(1, left);
        Assert.Equal(1, server.PlayerCount);
        Assert.Equal(RemoteState.Playing, bob.World.State);

        Join(rig, "ann");
        Assert.True(Math.Abs(server.Entities.Get<Walker>(rig.Module.Players[2]).X - 4.25) < 0.01, "the state is lost");
    }

    /// <summary>A client that never reads the reason is disconnected all the same.</summary>
    [Test]
    public void AKickedClientCannotStay()
    {
        using var rig = new PlayRig();
        Player ann = Join(rig, "ann");
        ann.Paused = true;
        Assert.True(rig.Module.Context.Kick(rig.Module.Players[0]));
        rig.Run(3000);
        ann.Paused = false;
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Closed, 1000));
        Assert.Equal(NetReason.Kicked, ann.World.CloseCode);
    }

    /// <summary>A player whose old connection hangs comes back with the same state, also on a full server.</summary>
    [Test]
    public void ANewConnectionTakesThePlaceOfTheOld()
    {
        using var rig = new PlayRig(maxPlayers: 1);
        GameServerContext server = rig.Module.Context;
        server.AdmitPlayer = request => JoinDecision.Accept(request.Login.Span[0], replace: true);
        int left = 0;
        server.PlayerLeft += _ => left++;
        Player old = Join(rig, "ann", 1);
        server.Entities.Get<Walker>(rig.Module.Players[0]).X = 4.25;

        Player other = rig.Add("bob", login: _ => new byte[] { 2 });
        Assert.True(rig.RunUntil(() => other.World.State == RemoteState.Closed, 5000));
        Assert.Equal<SessionRejectReason?>(SessionRejectReason.ServerFull, other.World.Rejected);

        old.Paused = true; // it does not hear or say anything
        Player again = Join(rig, "ann", 1);
        Assert.Equal(1, server.PlayerCount);
        Assert.Equal(1, left);
        Assert.Equal(2, rig.Module.Players.Count);
        Assert.True(Math.Abs(server.Entities.Get<Walker>(rig.Module.Players[1]).X - 4.25) < 0.01, "the state is lost");

        old.Paused = false;
        Assert.True(rig.RunUntil(() => old.World.State == RemoteState.Closed, 2000));
        Assert.Equal<SessionRejectReason?>(SessionRejectReason.Replaced, old.World.Rejected);
        rig.Run(2000);
        Assert.Equal(RemoteState.Playing, again.World.State);
        Assert.Equal(1, server.PlayerCount);
    }

    /// <summary>The game may answer a login later; the others play on meanwhile.</summary>
    [Test]
    public void ALoginCanBeDecidedLater()
    {
        using var rig = new PlayRig(loginSeconds: 3);
        GameServerContext server = rig.Module.Context;
        var answers = new Dictionary<string, TaskCompletionSource<JoinDecision>>();
        int joined = 0;
        server.PlayerJoined += _ => joined++;
        server.AdmitPlayer = request =>
        {
            if (request.Name == "bob") return JoinDecision.Accept(1);
            Assert.False(answers.ContainsKey(request.Name), "asked twice");
            return JoinDecision.Wait((answers[request.Name] = new TaskCompletionSource<JoinDecision>()).Task);
        };
        Player ann = rig.Add("ann");
        Player eve = rig.Add("eve");
        Player gone = rig.Add("gone");
        Player late = rig.Add("late");
        Player failed = rig.Add("failed");
        Player twice = rig.Add("twice");
        Join(rig, "bob");
        Assert.Equal(6, answers.Count);
        Assert.Equal(1, server.PlayerCount);
        Assert.Equal(RemoteState.Connecting, ann.World.State);

        gone.World.Dispose();
        gone.Paused = true;
        rig.Run(500);
        answers["ann"].SetResult(JoinDecision.Accept(2));
        answers["eve"].SetResult(JoinDecision.Refuse(Cheated));
        answers["gone"].SetResult(JoinDecision.Accept(3));
        answers["failed"].SetException(new InvalidOperationException("no disk"));
        answers["twice"].SetResult(JoinDecision.Wait(Task.FromResult(JoinDecision.Accept(4))));
        Assert.True(rig.RunUntil(() => ann.World.State == RemoteState.Playing, 5000));
        Assert.True(rig.RunUntil(() => late.World.State == RemoteState.Closed, 5000));
        Assert.Equal<SessionRejectReason?>(Cheated, eve.World.Rejected);
        Assert.Equal<SessionRejectReason?>(SessionRejectReason.LoginTimeout, late.World.Rejected);
        Assert.Equal<SessionRejectReason?>(SessionRejectReason.LoginRefused, twice.World.Rejected);
        Assert.Equal(NetReason.ProtocolError, failed.World.CloseCode);
        answers["late"].SetResult(JoinDecision.Accept(5));
        rig.Run(500);
        Assert.Equal(2, server.PlayerCount);
        Assert.Equal(2, joined);
        Assert.Throws<ArgumentOutOfRangeException>(static () => new PlayRig(loginSeconds: 15).Dispose());
    }

    /// <summary>Nothing moves while the world stands, but the players stay connected, and afterwards nobody is corrected.</summary>
    [Test]
    public void TheWorldCanStand()
    {
        using var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        bool stand = false;
        int clicks = 0;
        server.PauseWorld = () => stand;
        server.OnIntent(9, (_, _) => clicks++);
        Player ann = Join(rig, "ann");
        ann.Input = static _ => new WalkInput { Forward = true };
        rig.Run(1000);
        ref Walker walker = ref server.Entities.Get<Walker>(rig.Module.Players[0]);
        double before = walker.Z;
        ulong tick = server.World.Simulation.Clock.TickNumber;
        Assert.True(before > 9, "did not walk: " + before);

        stand = true;
        rig.Run(20);
        before = server.Entities.Get<Walker>(rig.Module.Players[0]).Z;
        tick = server.World.Simulation.Clock.TickNumber;
        Assert.True(ann.World.Send(9, [1]));
        server.RequestSave();
        rig.Run(20_000); // longer than a connection may be silent
        Assert.True(rig.Server.IsPaused);
        Assert.Equal(tick, server.World.Simulation.Clock.TickNumber);
        Assert.Equal(before, server.Entities.Get<Walker>(rig.Module.Players[0]).Z);
        Assert.Equal(RemoteState.Playing, ann.World.State);
        Assert.Equal(1, clicks);
        Assert.False(server.World.IsSaving, "the save does not end");
        Assert.True(Math.Abs(ann.Body!.State.Z - before) < 1, "the client walked away from the server");

        // A player may even join, and gets the land.
        Player bob = Join(rig, "bob");
        stand = false;
        rig.Run(1000);
        double most = 0;
        ann.Corrected = c => most = Math.Max(most, c);
        rig.Run(2000);
        Assert.True(server.Entities.Get<Walker>(rig.Module.Players[0]).Z > before + 1, "does not walk again");
        Assert.True(most < 0.001, "corrected by " + most);
        Assert.Equal(RemoteState.Playing, bob.World.State);
    }

    /// <summary>Actions of other threads run in order on the thread of the server.</summary>
    [Test]
    public void OtherThreadsPostActions()
    {
        var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        try
        {
            var ran = new List<int>();
            int thread = 0;
            var other = new Thread(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    int n = i;
                    Assert.True(server.Post(() =>
                    {
                        thread = Environment.CurrentManagedThreadId;
                        ran.Add(n);
                        if (n == 50) throw new InvalidOperationException("one bad command");
                        if (n == 99) server.Post(() => ran.Add(100));
                    }));
                }
            });
            other.Start();
            other.Join();
            Assert.Equal(0, ran.Count);
            rig.Server.Step();
            Assert.Equal(100, ran.Count);
            Assert.Equal(Environment.CurrentManagedThreadId, thread);
            rig.Server.Step();
            for (int i = 0; i <= 100; i++) Assert.Equal(i, ran[i]);
        }
        finally
        {
            rig.Dispose();
        }

        Assert.False(server.Post(static () => { }));
    }

    /// <summary>A save on request needs no autosave interval; these tests have none.</summary>
    [Test]
    public void ASaveCanBeRequested()
    {
        using var rig = new PlayRig();
        GameServerContext server = rig.Module.Context;
        Player ann = Join(rig, "ann");
        int saves = 0;
        server.World.Capturing += () => saves++;
        var body = new byte[12];
        BitConverter.TryWriteBytes(body.AsSpan(0), 8);
        BitConverter.TryWriteBytes(body.AsSpan(4), 40);
        BitConverter.TryWriteBytes(body.AsSpan(8), 8);
        Assert.True(ann.World.Send(WalkModule.PutBlock, body));
        rig.Run(200);
        Assert.True(rig.Server.UnsavedRegionCount > 0, "nothing to save");
        rig.Run(200);
        Assert.Equal(0, saves);
        for (int i = 0; i < 5; i++) server.RequestSave();
        Assert.True(rig.RunUntil(() =>
        {
            Thread.Sleep(1); // the disk is real, the clock of the test is not
            return rig.Server.UnsavedRegionCount == 0;
        }, 5000), rig.Server.UnsavedRegionCount + " regions are not saved");
        Assert.Equal(1, saves);
        Assert.Equal<string?>(null, rig.Server.SaveError);
    }

    private static Player Join(PlayRig rig, string name, byte id = 0)
    {
        Player player = rig.Add(name, login: id == 0 ? null : _ => new[] { id });
        Assert.True(rig.RunUntil(() => player.World.State == RemoteState.Playing, 5000), player.World.CloseReason ?? "still joining");
        return player;
    }
}
