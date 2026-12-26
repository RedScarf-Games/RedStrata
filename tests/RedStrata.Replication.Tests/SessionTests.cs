using System;
using RedStrata.Core.Mathematics;
using RedStrata.Net;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Tests;

/// <summary>Session handshake, convergence and message-robustness tests over NetServer/NetClient.</summary>
public sealed class SessionTests
{
    private const ulong Content = 0xC0FFEEUL;

    private static SessionDescriptor Descriptor(ulong content) => new(1, content, 7, 20, 1234);

    private static HelloMessage Hello(ulong content) => new(1, content, 7, "tester");

    /// <summary>Builds a server world with edits in four chunks around the origin.</summary>
    private static VoxelWorld EditedServerWorld(out BlockStateId plank)
    {
        VoxelWorld world = ChunkFx.NewWorld(out plank);
        world.SetBlock(new Int3(5, 12, 5), plank);
        world.SetBlock(new Int3(20, 12, 5), plank);
        world.SetBlock(new Int3(-3, 12, -7), plank);
        world.SetBlock(new Int3(40, 12, 40), plank);
        return world;
    }

    private static SimulatedNetwork NewSim(double loss = 0) =>
        new(new SimulatedNetworkOptions { Loss = loss, Seed = 7, LatencyMs = 5 });

    private static bool SameBytes(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private static bool WorldsMatch(VoxelWorld server, VoxelWorld client)
    {
        for (int x = -2; x <= 2; x++)
        {
            for (int z = -2; z <= 2; z++)
            {
                var pos = new ChunkPos(x, z);
                if (!SameBytes(ChunkFx.Canonical(server, pos), ChunkFx.Canonical(client, pos))) return false;
            }
        }
        return true;
    }

    [Test]
    public void Session_LossyLink_ClientWorldConverges()
    {
        var sim = NewSim(0.1);
        VoxelWorld server = EditedServerWorld(out _);
        var host = new SessionServerHost(server, Descriptor(Content)) { Focus = new ChunkPos(0, 0) };
        var clock = new SessManualClock();
        using var rig = new SessRig(clock, host.Tick, sim.CreateEndpoint(2, 7000), SessRig.ServerAddress,
            () => sim.CreateEndpoint(1, 4000), sim);
        host.Attach(rig.Server);

        NetClient net = rig.CreateClient(sim.CreateEndpoint(1, 4000));
        VoxelWorld clientWorld = ChunkFx.NewWorld(out _);
        var client = new ClientSession(net, clientWorld, 4, Hello(Content));

        bool converged = false;
        for (int i = 0; i < 6000 && !converged; i++)
        {
            rig.Step();
            client.Update();
            converged = client.IsReady && WorldsMatch(server, clientWorld);
        }
        Assert.True(converged, "client world did not converge to server world under 10% loss");
    }

    [Test]
    public void Session_HashMismatch_ClientGetsContentReject()
    {
        var sim = NewSim();
        VoxelWorld server = EditedServerWorld(out _);
        var host = new SessionServerHost(server, Descriptor(Content)) { Focus = new ChunkPos(0, 0) };
        var clock = new SessManualClock();
        using var rig = new SessRig(clock, host.Tick, sim.CreateEndpoint(2, 7000), SessRig.ServerAddress, () => sim.CreateEndpoint(1, 4000), sim);
        host.Attach(rig.Server);

        NetClient net = rig.CreateClient(sim.CreateEndpoint(1, 4000));
        var client = new ClientSession(net, ChunkFx.NewWorld(out _), 4, Hello(Content + 1));

        bool done = false;
        for (int i = 0; i < 500 && !done; i++)
        {
            rig.Step();
            client.Update();
            done = client.RejectReason != null;
        }
        Assert.True(done, "client did not receive a reject");
        Assert.True(client.RejectReason == SessionRejectReason.ContentMismatch, "wrong reject reason");
        Assert.False(client.IsReady, "rejected client must not be ready");
        Assert.True(host.Sessions.Count == 1 && host.Sessions[0].IsFinished, "server session should be finished");
    }

    [Test]
    public void Session_PeerWithoutTheEngineNumber_GetsVersionReject()
    {
        var sim = NewSim();
        var host = new SessionServerHost(EditedServerWorld(out _), Descriptor(Content)) { Focus = new ChunkPos(0, 0) };
        var clock = new SessManualClock();
        using var rig = new SessRig(clock, host.Tick, sim.CreateEndpoint(2, 7000), SessRig.ServerAddress, () => sim.CreateEndpoint(1, 4000), sim);
        host.Attach(rig.Server);

        // The hello of an older engine holds the plain version of the game.
        NetClient net = rig.CreateClient(sim.CreateEndpoint(1, 4000));
        bool sent = false;
        SessionRejectReason answer = SessionRejectReason.None;
        for (int i = 0; i < 500 && answer == SessionRejectReason.None; i++)
        {
            rig.Step();
            net.Update();
            while (net.Poll(out NetEvent ev))
            {
                if (ev.Type == NetEventType.Connected && !sent) sent = net.Send(SessionMessages.ChannelControl, SessionMessages.EncodeHello(Hello(Content)));
                else if (ev.Type == NetEventType.Message) SessionMessages.TryDecodeReject(ev.Payload.Span, out answer);
            }
        }
        Assert.True(sent, "the hello was not sent");
        Assert.Equal(SessionRejectReason.VersionMismatch, answer);
    }

    [Test]
    public void Session_ServerWithoutTheEngineNumber_RefusesTheClient()
    {
        var sim = NewSim();
        var clock = new SessManualClock();
        NetServer? server = null;

        // An older server compares the number in the hello with the plain version of its game.
        void Tick()
        {
            while (server!.Poll(out NetEvent ev))
            {
                if (ev.Type != NetEventType.Message || !SessionMessages.TryDecodeHello(ev.Payload.Span, out HelloMessage hello)) continue;
                SessionRejectReason reason = hello.ProtocolVersion != Descriptor(Content).ProtocolVersion ? SessionRejectReason.VersionMismatch
                    : SessionRejectReason.None;
                server.Send(ev.Connection, SessionMessages.ChannelControl, SessionMessages.EncodeReject(reason));
            }
        }

        using var rig = new SessRig(clock, Tick, sim.CreateEndpoint(2, 7000), SessRig.ServerAddress, () => sim.CreateEndpoint(1, 4000), sim);
        server = rig.Server;
        var client = new ClientSession(rig.CreateClient(sim.CreateEndpoint(1, 4000)), ChunkFx.NewWorld(out _), 4, Hello(Content));
        for (int i = 0; i < 500 && client.RejectReason is null; i++)
        {
            rig.Step();
            client.Update();
        }

        Assert.False(client.IsReady);
        Assert.Equal((SessionRejectReason?)SessionRejectReason.VersionMismatch, client.RejectReason);
    }

    [Test]
    public void Session_WireVersion_DiffersFromEveryPlainVersion()
    {
        foreach (uint version in new uint[] { 0, 1, 2, 7, 1000, int.MaxValue })
        {
            uint wire = SessionMessages.WireVersion(version);
            Assert.True(wire > int.MaxValue, "the highest bit marks a peer with an engine number");
            Assert.NotEqual(wire, SessionMessages.WireVersion(version + 1));
        }
    }

    [Test]
    public void Session_MalformedMessages_DroppedWithoutFault()
    {
        var sim = NewSim();
        VoxelWorld server = EditedServerWorld(out _);
        var host = new SessionServerHost(server, Descriptor(Content)) { Focus = new ChunkPos(0, 0) };
        var clock = new SessManualClock();
        using var rig = new SessRig(clock, host.Tick, sim.CreateEndpoint(2, 7000), SessRig.ServerAddress, () => sim.CreateEndpoint(1, 4000), sim);
        host.Attach(rig.Server);

        NetClient net = rig.CreateClient(sim.CreateEndpoint(1, 4000));
        var client = new ClientSession(net, ChunkFx.NewWorld(out _), 4, Hello(Content));

        // Client sends a truncated hello before the handshake completes, then garbage after.
        net.Send(0, new byte[] { 0x01 });
        for (int i = 0; i < 500 && !client.IsReady; i++)
        {
            rig.Step();
            client.Update();
        }
        Assert.True(client.IsReady, "client should become ready");

        net.Send(0, new byte[] { 0x31 });
        net.Send(0, new byte[] { 0xFF });
        for (int i = 0; i < 20; i++)
        {
            rig.Step();
            client.Update();
        }
        Assert.True(client.IsReady, "session should survive malformed control messages");
        Assert.True(host.Sessions.Count == 1 && host.Sessions[0].IsReady, "server session should still be ready");
    }

    [Test]
    public void Session_Intent_RoundTripsToServer()
    {
        var sim = NewSim();
        VoxelWorld server = EditedServerWorld(out _);
        var host = new SessionServerHost(server, Descriptor(Content)) { Focus = new ChunkPos(0, 0) };
        var clock = new SessManualClock();
        using var rig = new SessRig(clock, host.Tick, sim.CreateEndpoint(2, 7000), SessRig.ServerAddress, () => sim.CreateEndpoint(1, 4000), sim);
        host.Attach(rig.Server);

        NetClient net = rig.CreateClient(sim.CreateEndpoint(1, 4000));
        var client = new ClientSession(net, ChunkFx.NewWorld(out _), 4, Hello(Content));
        for (int i = 0; i < 500 && !client.IsReady; i++)
        {
            rig.Step();
            client.Update();
        }
        Assert.True(client.IsReady, "client should become ready");

        Assert.True(client.SendIntent(new byte[] { 1, 2, 3 }), "intent should be sent");
        byte[]? intent = null;
        for (int i = 0; i < 500 && intent == null; i++)
        {
            rig.Step();
            client.Update();
            if (host.Sessions.Count == 1 && host.Sessions[0].TryTakeIntent(out byte[] got)) intent = got;
        }
        Assert.NotNull(intent, "server did not receive intent");
        Assert.True(intent![0] == 0x30 && intent.Length == 4, "intent should carry type 0x30 and payload");

        // The client sends no more than the queue takes, until the server confirms some.
        ServerSession session = host.Sessions[0];
        Assert.False(client.SendIntent(new byte[ClientSession.MaxIntentBytes]), "too large");
        const int Limit = ServerSession.MaxQueuedIntents;
        for (int i = 0; i < Limit - 1; i++) // the one before is not confirmed yet
        {
            Assert.True(client.SendIntent([(byte)i]), "intent " + i);
            rig.Step(); // or the channel is full before the queue
            client.Update();
        }

        Assert.False(client.SendIntent([1]), "above the limit");

        Assert.False(client.ConfirmIntents(Limit + 1), "more than were sent");
        for (int i = 0; i < 300; i++)
        {
            rig.Step();
            client.Update();
        }

        Assert.True(client.ConfirmIntents(session.IntentsTaken), "taken " + session.IntentsTaken);
        Assert.True(client.SendIntent([Limit - 1]), "room for one");
        Assert.False(client.SendIntent([1]), "above the limit");
        for (int i = 0; i < 300; i++)
        {
            rig.Step();
            client.Update();
        }

        for (int i = 0; i < Limit; i++)
        {
            Assert.True(session.TryTakeIntent(out byte[] queued));
            Assert.Equal((byte)i, queued[1]);
        }

        Assert.False(session.TryTakeIntent(out _));
        Assert.Equal((ulong)Limit + 1, session.IntentsTaken);

        // One that does not keep to it is disconnected.
        for (int i = 0; i <= Limit; i++)
        {
            net.Send(SessionMessages.ChannelControl, [SessionMessages.TypeIntent, 1]);
            rig.Step();
            client.Update();
        }

        for (int i = 0; i < 300; i++)
        {
            rig.Step();
            client.Update();
        }

        Assert.True(session.IsFinished && net.State == NetClientState.Disconnected && net.Reason == NetReason.ProtocolError, net.State + " " + net.Reason);
    }

    [Test]
    public void Session_ChannelsOfTheEngineAreChecked()
    {
        ChannelKind[] engine = new NetConfig().Channels;
        SessionMessages.Validate(new NetConfig());
        SessionMessages.Validate(new NetConfig { Channels = [.. engine, ChannelKind.Unreliable] });
        Assert.Throws<ArgumentException>(() => SessionMessages.Validate(new NetConfig { Channels = engine[..3] }));
        Assert.Throws<ArgumentException>(() => SessionMessages.Validate(new NetConfig { Channels = [ChannelKind.Unreliable, .. engine] }));
        Assert.Throws<ArgumentException>(() => SessionMessages.Validate(new NetConfig { MaxMessageSize = 0 }));
        Assert.Throws<ArgumentException>(() => new NetConfig { Channels = [] }.Validate());
        Assert.Throws<ArgumentNullException>(() => new NetConfig { Channels = null! });
    }

    [Test]
    public void Session_NobodyWritesTheChannelsOfASharedConfig()
    {
        var plain = new NetConfig();
        ChannelKind[] mine = plain.Channels;
        var config = new NetConfig { Channels = mine };
        mine[0] = ChannelKind.Unreliable;
        config.Channels[0] = ChannelKind.Unreliable;
        NetConfig other = config with { ProtocolVersion = 2 };
        other.Channels[0] = ChannelKind.Unreliable;
        foreach (NetConfig one in new[] { plain, config, other, new NetConfig() })
        {
            SessionMessages.Validate(one);
            Assert.Equal(ChannelKind.ReliableOrdered, one.Channels[0]);
        }
    }

    [Test]
    public void Session_HelloCarriesTheLogin()
    {
        byte[] sent = SessionMessages.EncodeHello(new HelloMessage(1, 2, 3, "ann") { Login = new byte[] { 9, 8 } });
        Assert.True(SessionMessages.TryDecodeHello(sent, out HelloMessage hello));
        Assert.Equal("ann", hello.Name);
        Assert.True(hello.Login.Span.SequenceEqual(new byte[] { 9, 8 }), "the login changed");
        Assert.False(SessionMessages.TryDecodeHello(sent.AsSpan(0, sent.Length - 1), out _), "truncated login");

        // The hello of an engine that knew no login ends after the name. It has to be read, or its player waits for an answer in vain.
        byte[] plain = SessionMessages.EncodeHello(new HelloMessage(1, 2, 3, "ann"));
        Assert.True(SessionMessages.TryDecodeHello(plain.AsSpan(0, plain.Length - 1), out hello));
        Assert.Equal(0, hello.Login.Length);
        Assert.Throws<ArgumentException>(() => SessionMessages.EncodeHello(new HelloMessage(1, 2, 3, "ann") { Login = new byte[SessionMessages.MaxLoginBytes + 1] }));
    }

    [Test]
    public void Session_DecodersRejectGarbage()
    {
        Assert.False(SessionMessages.TryDecodeHello(new byte[] { 0x01 }, out _), "truncated hello");
        Assert.False(SessionMessages.TryDecodeWelcome(new byte[] { 0x02, 1 }, out _), "truncated welcome");
        Assert.False(SessionMessages.TryDecodeReject(new byte[] { 0x03 }, out _), "truncated reject");
        foreach (SessionRejectReason reason in Enum.GetValues<SessionRejectReason>())
        {
            Assert.True(SessionMessages.TryDecodeReject(SessionMessages.EncodeReject(reason), out SessionRejectReason read), reason.ToString());
            Assert.Equal(reason, read);
        }

        foreach (byte unknown in new byte[] { 13, 127 })
        {
            Assert.True(SessionMessages.TryDecodeReject(new byte[] { 0x03, unknown }, out SessionRejectReason read), "unknown reason");
            Assert.Equal(SessionRejectReason.None, read);
        }

        foreach (byte game in new byte[] { 128, 255 })
        {
            Assert.True(SessionMessages.TryDecodeReject(new byte[] { 0x03, game }, out SessionRejectReason read), "reason of a game");
            Assert.Equal((SessionRejectReason)game, read);
        }

        Assert.False(SessionMessages.TryDecodeReject(new byte[] { 0x03, 7, 0 }, out _), "reject with a trailing byte");
        Assert.False(SessionMessages.TryDecodeAck(new byte[] { 0x04, 1, 2 }, out _, out _), "truncated ack");
    }
}
