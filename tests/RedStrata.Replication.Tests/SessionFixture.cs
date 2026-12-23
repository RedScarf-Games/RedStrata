using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Net;
using RedStrata.Replication.Chunks;
using RedStrata.Replication.Session;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Tests;

/// <summary>Server-side host: one ChunkStreamer and one ServerSession per connection.</summary>
internal sealed class SessionServerHost
{
    private readonly VoxelWorld _world;
    private readonly SessionDescriptor _descriptor;

    /// <summary>Sessions in connection order; finished sessions are kept so tests can inspect them.</summary>
    public List<ServerSession> Sessions { get; } = new();

    /// <summary>Focus chunk used for streaming.</summary>
    public ChunkPos Focus;

    /// <summary>Underlying network server; set by <see cref="Attach"/>.</summary>
    public NetServer? Net { get; private set; }

    public SessionServerHost(VoxelWorld world, SessionDescriptor descriptor)
    {
        _world = world;
        _descriptor = descriptor;
    }

    /// <summary>Connects the host to the server it drives.</summary>
    public void Attach(NetServer net) => Net = net;

    /// <summary>One server tick: dispatch events, then stream chunks for every session.</summary>
    public void Tick()
    {
        NetServer net = Net ?? throw new InvalidOperationException("host not attached");
        while (net.Poll(out NetEvent ev))
        {
            if (ev.Type == NetEventType.Connected)
            {
                var streamer = new ChunkStreamer(_world, new ChunkStreamerOptions());
                Sessions.Add(new ServerSession(net, ev.Connection, streamer, _descriptor));
                continue;
            }
            foreach (ServerSession s in Sessions)
            {
                s.HandleEvent(in ev);
            }
        }
        foreach (ServerSession s in Sessions)
        {
            s.Tick(Focus);
        }
    }
}
