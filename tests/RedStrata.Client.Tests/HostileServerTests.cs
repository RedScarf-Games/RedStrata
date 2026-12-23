using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;
using RedStrata.Replication.Chunks;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Client.Tests;

/// <summary>A server that breaks the rules: the client leaves it, keeps little and never throws out of Update.</summary>
public sealed class HostileServerTests
{
    private const uint Self = 1;

    /// <summary>A server that only speaks the transport and sends what a test wants.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly PlayRig _rig = new(); // for its materials and options
        private readonly ISigningKey _key = EcdsaIdentityKey.Generate();
        private readonly NetServer _net;
        private ConnectionId _connection;

        public FakeServer(Func<RemoteWorldOptions, RemoteWorldOptions>? change = null)
        {
            NetAddress address = NetAddress.Sim(9, 9000);
            var handshake = new ServerHandshake(_rig.NetConfig, BclCryptoProvider.Instance, _key, (_, _) => NetReason.None);
            _net = new NetServer(_rig.NetConfig, _rig.Sim.CreateEndpoint(9, 9000), handshake, _rig.Sim);
            RemoteWorldOptions options = _rig.Options("alice") with
            {
                Server = address,
                Trust = new PinnedTrustStore(BclCryptoProvider.Instance, address, PinnedTrustStore.Fingerprint(BclCryptoProvider.Instance, _key.PublicKey)),
            };
            Client = RemoteWorld.Connect(change?.Invoke(options) ?? options);
            for (int i = 0; i < 200 && !GotHello; i++) Turn();
            Assert.True(GotHello);
        }

        public RemoteWorld Client { get; }

        public bool GotHello { get; private set; }

        public void Turn()
        {
            _rig.Sim.Advance(10);
            _net.Update();
            while (_net.Poll(out NetEvent ev))
            {
                _connection = ev.Connection;
                if (ev.Type == NetEventType.Message && ev.Payload.Span[0] == SessionMessages.TypeHello) GotHello = true;
            }

            Client.Update();
        }

        public void Send(byte channel, ReadOnlySpan<byte> message)
        {
            _net.Send(_connection, channel, message);
            Turn();
            Turn();
        }

        public void Welcome(uint tickRate = 60, ulong seed = 77) =>
            Send(SessionMessages.ChannelControl, SessionMessages.EncodeWelcome(new WelcomeMessage(tickRate, seed, 0, Self)));

        public void Chunk(int x, int z, ulong order)
        {
            using var w = new ByteWriter();
            ChunkMessages.WriteChunk(w, new ChunkPos(x, z), order, null);
            Send(SessionMessages.ChannelChunks, w.WrittenSpan);
        }

        public void Play()
        {
            Welcome();
            ulong order = 0;
            for (int x = -1; x <= 1; x++)
            {
                for (int z = -1; z <= 1; z++) Chunk(x, z, ++order);
            }

            Send(SessionMessages.ChannelEntities, Snapshot(1, 0, Self, new Walker { X = 8, Y = 25, Z = 8 }));
            Assert.Equal(RemoteState.Playing, Client.State, Client.CloseReason ?? "");
        }

        public void Dispose()
        {
            Client.Dispose();
            _key.Dispose();
            _rig.Dispose();
        }
    }

    private static byte[] Snapshot(ulong id, ulong lastInput, uint firstNetId, params Walker[] walkers)
    {
        using var w = new ByteWriter();
        w.WriteU64(id);
        w.WriteVarU64(lastInput);
        w.WriteU8(66);
        w.WriteU8(1);
        w.WriteVarU64(0);
        w.WriteVarU32((uint)walkers.Length);
        for (int i = 0; i < walkers.Length; i++)
        {
            w.WriteVarU32(firstNetId + (uint)i);
            w.WriteU8(0);
            w.WriteVarU32(2);
            w.WriteU8(255);
            w.WriteU16(0);
            w.WriteVarU32(0);
            w.WriteU8(0);
            w.WriteU16(1);
            w.WriteBlob(MemoryMarshal.AsBytes(new ReadOnlySpan<Walker>(in walkers[i])));
        }

        return w.ToArray();
    }

    private static void ExpectLeft(FakeServer server, string what)
    {
        Assert.Equal(RemoteState.Closed, server.Client.State, what);
        Assert.NotNull(server.Client.CloseReason);
        Assert.False(server.Client.Send(1, [1]));
        Assert.Equal(0UL, server.Client.SendInput([1]));
        server.Turn();
    }

    [Test]
    public void AnImpossibleWelcomeIsRefused()
    {
        foreach (uint rate in new uint[] { 0, RemoteWorld.MaxTickRate + 1, uint.MaxValue })
        {
            using var server = new FakeServer();
            server.Welcome(rate);
            ExpectLeft(server, "tick rate " + rate);
            Assert.Throws<InvalidOperationException>(() => _ = server.Client.Jobs);
        }

        // Things before the welcome, and a second one, have no effect.
        using var early = new FakeServer();
        early.Send(SessionMessages.ChannelEntities, Snapshot(1, 0, Self, default(Walker)));
        early.Chunk(0, 0, 1);
        Assert.Equal((RemoteState.Connecting, 0L), (early.Client.State, early.Client.SnapshotTick));
        early.Play();
        early.Welcome(20, 5);
        Assert.Equal((RemoteState.Playing, 60), (early.Client.State, early.Client.TickRate));
    }

    [Test]
    public void ImpossibleSnapshotsEndTheConnection()
    {
        Walker good = new() { X = 8, Y = 25, Z = 8 };
        byte[] valid = Snapshot(2, 0, Self, good);
        var cases = new List<(string What, byte[] Packet)>
        {
            ("not a number", Snapshot(2, 0, Self, good with { Y = double.NaN })),
            ("infinite", Snapshot(2, 0, Self, good with { X = double.NegativeInfinity })),
            ("far away", Snapshot(2, 0, Self, good with { Z = 1e300 })),
            ("bad yaw of another", Snapshot(2, 0, Self, good, good with { Yaw = double.PositiveInfinity })),
            ("input that was never sent", Snapshot(2, 500, Self, good)),
            ("input that was never sent", Snapshot(2, ulong.MaxValue, Self, good)),
            ("snapshot number", Snapshot(ulong.MaxValue, 0, Self, good)),
            ("cut", valid[..^1]),
            ("longer", [.. valid, 0]),
            ("empty body", [1, 2, 3]),
        };
        foreach ((string what, byte[] packet) in cases)
        {
            using var server = new FakeServer();
            server.Play();
            var body = new PredictedBody<Walker, WalkInput>(server.Client, new WalkRules(() => server.Client.Collision));
            Assert.True(body.IsReady);
            server.Send(SessionMessages.ChannelEntities, packet);
            ExpectLeft(server, what);
            Assert.False(body.Step(default));
        }
    }

    /// <summary>A valid place with an absurd speed must not stall the steps that the client makes again.</summary>
    [Test]
    public void AbsurdSpeedsDoNotStallTheClient()
    {
        foreach (double speed in new[] { 1e4, 1e6, 1e9, 1e300, double.MaxValue, double.PositiveInfinity, double.NaN })
        {
            foreach (int sign in new[] { 1, -1 })
            {
                using var server = new FakeServer();
                server.Play();
                var body = new PredictedBody<Walker, WalkInput>(server.Client, new WalkRules(() => server.Client.Collision));
                for (int i = 0; i < 5; i++) Assert.True(body.Step(new WalkInput { Forward = true }));
                var watch = Stopwatch.StartNew();
                server.Send(SessionMessages.ChannelEntities, Snapshot(2, 0, Self, new Walker { X = 8, Y = 25, Z = 8, SpeedX = speed, SpeedY = sign * speed, SpeedZ = speed }));
                Assert.True(watch.ElapsedMilliseconds < 1000, speed + " took " + watch.ElapsedMilliseconds + " ms");
                if (sign > 0) ExpectLeft(server, "speed " + speed);
            }
        }
    }

    /// <summary>A welcome that cannot be read, a rejection that cannot be read, and none at all.</summary>
    [Test]
    public void AServerThatDoesNotLetThePlayerInIsLeft()
    {
        foreach (byte[] message in new byte[][] { [SessionMessages.TypeWelcome, 60], [SessionMessages.TypeReject], [] })
        {
            using var server = new FakeServer();
            if (message.Length > 0) server.Send(SessionMessages.ChannelControl, message);
            else for (int i = 0; i < 1600; i++) server.Turn();
            ExpectLeft(server, "message of " + message.Length);
        }
    }

    /// <summary>A server cannot make the client keep more and more.</summary>
    [Test]
    public void EntitiesAndChunksAreBounded()
    {
        using (var server = new FakeServer(o => o with { MaxEntities = 60 }))
        {
            server.Play();
            for (ulong id = 2; id < 40 && server.Client.State != RemoteState.Closed; id++)
            {
                server.Send(SessionMessages.ChannelEntities, Snapshot(id, 0, (uint)(id * 10), new Walker[10]));
                Assert.True(server.Client.Entities.EntityCount <= 60);
            }

            ExpectLeft(server, "entities");
        }

        using (var server = new FakeServer(o => o with { MaxChunks = 20 }))
        {
            server.Play();
            for (int i = 0; i < 11; i++) server.Chunk(100 + i, 0, 100 + (ulong)i);
            Assert.Equal(RemoteState.Playing, server.Client.State);
            server.Chunk(200, 0, 200);
            ExpectLeft(server, "chunks");
        }

        foreach (byte[] bad in new byte[][] { [0x10], [0x12, 0], [0x10, 0, 0, 0, 0x80, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0] })
        {
            using var server = new FakeServer();
            server.Play();
            server.Send(SessionMessages.ChannelChunks, bad);
            ExpectLeft(server, "chunk message");
        }
    }

    /// <summary>Random and changed messages on every channel. The client may leave, but Update never throws.</summary>
    [Test]
    public void FuzzedMessagesDoNoHarm()
    {
        ulong rng = 99;
        int Next(int below)
        {
            rng = (rng * 6364136223846793005UL) + 1442695040888963407UL;
            return (int)((rng >> 33) % (ulong)below);
        }

        using var chunk = new ByteWriter();
        ChunkMessages.WriteChunk(chunk, new ChunkPos(1, 0), 50, null);
        int left = 0;
        for (int round = 0; round < 60; round++)
        {
            using var server = new FakeServer(o => o with { WorkerThreads = 1 });
            if (round % 4 != 0) server.Play();
            for (int i = 0; i < 60 && server.Client.State != RemoteState.Closed; i++)
            {
                byte[] message = Next(4) switch
                {
                    0 => Snapshot((ulong)i + 2, 0, Self, new Walker { X = 8, Y = 25, Z = 8 }, default),
                    1 => chunk.WrittenSpan.ToArray(),
                    2 => SessionMessages.EncodeWelcome(new WelcomeMessage(60, 1, 2, Self)),
                    _ => new byte[1 + Next(100)],
                };
                for (int c = Next(3); c >= 0; c--) message[Next(message.Length)] = (byte)Next(256);
                server.Send((byte)Next(4), message);
            }

            left += server.Client.State == RemoteState.Closed ? 1 : 0;
        }

        Assert.True(left > 20, left + " of 60 were left");
    }

    /// <summary>An error in the game's own code is not hidden, and the connection does not stay open half made.</summary>
    [Test]
    public void AnErrorOfTheGameComesOut()
    {
        using var server = new FakeServer(o => o with { Field = _ => throw new NotSupportedException("no terrain") });
        Assert.Throws<NotSupportedException>(() => server.Welcome());
        Assert.Equal(RemoteState.Closed, server.Client.State);
        server.Turn();
    }
}
