using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Net;
using RedStrata.Net.Handshake;
using RedStrata.Net.Security;
using RedStrata.Replication;
using RedStrata.Replication.Session;
using RedStrata.World.Voxels;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>A client with its own net stack, session, entity mirror and voxel world.</summary>
internal sealed class ServerGameClient
{
    private readonly ServerGameHarness _h;
    private readonly ServerGameAckPort _port;

    /// <summary>Client-side net endpoint.</summary>
    public NetClient Net { get; }

    /// <summary>Client session.</summary>
    public ClientSession Session { get; }

    /// <summary>Local voxel world.</summary>
    public VoxelWorld Voxels { get; }

    /// <summary>Local entity world filled by the mirror.</summary>
    public EntityWorld Entities { get; } = new EntityWorld();

    /// <summary>Mirror that applies replication payloads.</summary>
    public EntityMirror Mirror { get; }

    /// <summary>Player name.</summary>
    public string Name { get; }

    /// <summary>Creates and connects a client on the simulated network.</summary>
    public ServerGameClient(ServerGameHarness h, string name, ushort port, int acceptRadius)
    {
        _h = h;
        Name = name;
        Mirror = new EntityMirror(ServerGameRig.CreateCodecs(), Entities);
        _port = new ServerGameAckPort(Mirror);
        Voxels = new VoxelWorld(WorldLayout.Standard, h.Materials, new ServerGameBlankField());
        var socket = h.Sim.CreateEndpoint(1, port);
        var trust = new PinnedTrustStore(h.Crypto, ServerGameHarness.ServerAddress, h.Fingerprint);
        Net = new NetClient(h.NetConfig, socket,
            new ClientHandshake(h.NetConfig, h.Crypto, ServerGameHarness.ServerAddress, trust, ServerGameRig.Payload),
            ServerGameHarness.ServerAddress, h.Sim);
        Net.Connect();
        ulong content = SessionMessages.ContentHash(0, h.Materials, WorldLayout.Standard);
        var hello = new HelloMessage(h.NetConfig.ProtocolVersion, content, ServerGameRig.CreateCodecs().SchemaHash, name);
        Session = new ClientSession(Net, Voxels, acceptRadius, hello, _port);
    }

    /// <summary>Runs one client update.</summary>
    public void Update()
    {
        Session.Update();
        Session.ConfirmIntents(Mirror.IntentsTaken);
    }

    /// <summary>True when the server has accepted the session.</summary>
    public bool IsReady => Session.IsReady;

    /// <summary>Sends an intent body; body[0] is the intent type.</summary>
    public bool SendIntent(ReadOnlySpan<byte> body) => Session.SendIntent(body);
}

/// <summary>Entity port that feeds replication payloads into the mirror and reports acks.</summary>
internal sealed class ServerGameAckPort : ISessionEntityPort
{
    private bool _pending;

    /// <summary>Creates the port over a mirror.</summary>
    public ServerGameAckPort(EntityMirror mirror) => Mirror = mirror;

    /// <summary>Mirror that receives payloads.</summary>
    public EntityMirror Mirror { get; }

    /// <summary>Records an ack from the server; unused on the client.</summary>
    public void OnAck(ulong snapshotId, uint earlier)
    {
    }

    /// <summary>Applies an entity payload; marks an ack pending when applied.</summary>
    public void OnEntityPayload(ReadOnlySpan<byte> payload)
    {
        if (Mirror.Apply(payload) == ReplicationApplyResult.Applied) _pending = true;
    }

    /// <summary>Returns the last applied snapshot once when pending.</summary>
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
