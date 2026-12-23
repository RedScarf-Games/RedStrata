using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Replication;
using RedStrata.Replication.Chunks;
using RedStrata.Replication.Session;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Tests;

/// <summary>Server-side entity port that feeds client snapshot acknowledgements into the session's ClientView.</summary>
internal sealed class SessionAckServerPort : ISessionEntityPort
{
    private readonly ClientView _view;

    public SessionAckServerPort(ClientView view) => _view = view;

    public void OnAck(ulong snapshotId, uint earlier)
    {
        if (snapshotId == 0 || snapshotId > long.MaxValue) return;
        _view.Acknowledge((long)snapshotId, earlier);
    }

    public void OnEntityPayload(ReadOnlySpan<byte> payload)
    {
    }
}

/// <summary>Client-side entity port: applies entity payloads to a mirror and reports the applied snapshot id once per update.</summary>
internal sealed class SessionAckClientPort : ISessionEntityPort
{
    private bool _pending;

    public SessionAckClientPort(EntityMirror mirror) => Mirror = mirror;

    public EntityMirror Mirror { get; }

    public void OnAck(ulong snapshotId, uint earlier)
    {
    }

    public void OnEntityPayload(ReadOnlySpan<byte> payload)
    {
        if (Mirror.Apply(payload) == ReplicationApplyResult.Applied) _pending = true;
    }

    public bool TryGetAck(out ulong snapshotId, out uint earlier)
    {
        earlier = Mirror.AppliedBefore;
        if (_pending)
        {
            _pending = false;
            snapshotId = (ulong)Mirror.LastApplied;
            return true;
        }
        snapshotId = 0;
        return false;
    }
}

/// <summary>Server host that builds entity replication per session each tick and records packet sizes for session 0.</summary>
internal sealed class SessionAckHost
{
    private readonly VoxelWorld _world;
    private readonly SessionDescriptor _descriptor;
    private readonly ReplServer _repl;
    private readonly List<ClientView> _views = new();
    private readonly List<ServerSession> _sessions = new();

    public SessionAckHost(VoxelWorld world, SessionDescriptor descriptor, ReplServer repl)
    {
        _world = world;
        _descriptor = descriptor;
        _repl = repl;
    }

    /// <summary>Network server; assigned after the rig is created.</summary>
    public NetServer? Net { get; set; }

    /// <summary>Encoded packet sizes built for session 0, in tick order.</summary>
    public List<int> PacketSizes { get; } = new();

    /// <summary>View of session 0, or null before a connection exists.</summary>
    public ClientView? FirstView => _views.Count > 0 ? _views[0] : null;

    /// <summary>One server tick: dispatch events, replicate entities per session, then stream chunks.</summary>
    public void Tick()
    {
        NetServer net = Net ?? throw new InvalidOperationException("host not attached");
        while (net.Poll(out NetEvent ev))
        {
            if (ev.Type == NetEventType.Connected)
            {
                var view = new ClientView();
                _views.Add(view);
                var streamer = new ChunkStreamer(_world, new ChunkStreamerOptions());
                _sessions.Add(new ServerSession(net, ev.Connection, streamer, _descriptor, new SessionAckServerPort(view)));
                continue;
            }
            foreach (ServerSession s in _sessions)
            {
                s.HandleEvent(in ev);
            }
        }
        _repl.Replicator.Tick();
        for (int i = 0; i < _sessions.Count; i++)
        {
            using ByteWriter writer = new ByteWriter(65536);
            if (_repl.Replicator.Build(_views[i], writer) > 0)
            {
                byte[] packet = writer.ToArray();
                _sessions[i].SendEntityUpdate(packet);
                if (i == 0) PacketSizes.Add(packet.Length);
            }
        }
        foreach (ServerSession s in _sessions)
        {
            s.Tick(new ChunkPos(0, 0));
        }
    }
}

/// <summary>Server, client and simulated network wired together for entity ack tests.</summary>
internal sealed class SessionAckRig : IDisposable
{
    private const ulong Content = 0xC0FFEEUL;

    private readonly SessManualClock _clock = new SessManualClock();
    private readonly SimulatedNetwork _sim;
    private readonly SessRig _rig;

    public SessionAckRig(double loss, int entityCount)
    {
        _sim = new SimulatedNetwork(new SimulatedNetworkOptions { Loss = loss, Seed = 7, LatencyMs = 5 });
        Repl = new ReplServer(new ReplicationOptions());
        for (int i = 0; i < entityCount; i++)
        {
            Entities.Add(Repl.Spawn(i, 0.0, 0.0, 100 + i));
        }
        var descriptor = new SessionDescriptor(1, Content, 7, 20, 1234);
        Host = new SessionAckHost(ChunkFx.NewWorld(out _), descriptor, Repl);
        _rig = new SessRig(_clock, Host.Tick, _sim.CreateEndpoint(2, 7000), SessRig.ServerAddress,
            () => _sim.CreateEndpoint(1, 4000), _sim);
        Host.Net = _rig.Server;

        NetClient net = _rig.CreateClient(_sim.CreateEndpoint(1, 4000));
        Mirror = new EntityMirror(Repl.Registry, new EntityWorld());
        Port = new SessionAckClientPort(Mirror);
        Client = new ClientSession(net, ChunkFx.NewWorld(out _), 4, new HelloMessage(1, Content, 7, "tester"), Port);
    }

    public ReplServer Repl { get; }

    public SessionAckHost Host { get; }

    public EntityMirror Mirror { get; }

    public SessionAckClientPort Port { get; }

    public ClientSession Client { get; }

    /// <summary>Server entities spawned in the rig, in creation order.</summary>
    public List<Entity> Entities { get; } = new();

    /// <summary>Advances one tick on both ends.</summary>
    public void Step()
    {
        _rig.Step();
        Client.Update();
    }

    /// <summary>True when every server entity exists on the client with the same Hp value.</summary>
    public bool Converged()
    {
        foreach (Entity e in Entities)
        {
            uint netId = Repl.NetIdOf(e);
            if (!Mirror.TryGetEntity(netId, out Entity mirrored)) return false;
            if (!Mirror.World.TryGet<Hp>(mirrored, out Hp hp)) return false;
            if (hp.Value != Repl.World.Get<Hp>(e).Value) return false;
        }
        return true;
    }

    public void Dispose() => _rig.Dispose();
}

/// <summary>Verifies that the client's entity acks reach the server view and reduce replication cost.</summary>
public sealed class SessionAckTests
{
    [Test]
    public void SessionAck_ServerViewGetsNonzeroLastAcknowledged()
    {
        using var rig = new SessionAckRig(0.0, 10);
        bool acked = false;
        for (int i = 0; i < 600 && !acked; i++)
        {
            rig.Step();
            acked = rig.Host.FirstView is { LastAcknowledged: > 0 };
        }
        Assert.True(acked, "server view never received a client entity ack");
    }

    [Test]
    public void SessionAck_UnchangedEntityUpdatesBecomeSmall()
    {
        using var rig = new SessionAckRig(0.0, 20);
        for (int i = 0; i < 300; i++)
        {
            rig.Step();
        }
        List<int> sizes = rig.Host.PacketSizes;
        Assert.True(sizes.Count > 10, "expected many packets for session 0");
        int full = sizes[0];
        int steady = sizes[sizes.Count - 1];
        Assert.True(steady * 2 < full, "unchanged entity updates should be delta-encoded and much smaller than the full snapshot");
    }

    [Test]
    public void SessionAck_EntitiesConvergeUnderLoss()
    {
        using var rig = new SessionAckRig(0.2, 20);
        bool converged = false;
        for (int i = 0; i < 6000 && !converged; i++)
        {
            if (i < 100)
            {
                // Keep changing values for the first 100 ticks so the stream carries real deltas.
                foreach (Entity e in rig.Entities)
                {
                    rig.Repl.World.Set(e, new Hp { Value = i * 3 + (int)rig.Repl.NetIdOf(e) });
                }
            }
            rig.Step();
            converged = i >= 100 && rig.Converged();
        }
        Assert.True(converged, "client entities did not converge to server values under 20% loss");
    }
}
