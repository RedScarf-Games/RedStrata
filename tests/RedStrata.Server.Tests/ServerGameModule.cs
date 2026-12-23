using RedStrata.Server.BuiltIn;
using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;

namespace RedStrata.Server.Tests;

/// <summary>Test game module: spawns players with a position and records intents.</summary>
internal sealed class ServerGameModule : IGameModule
{
    /// <summary>Intent type recorded by the handler.</summary>
    public const byte RecordType = 0x01;

    /// <summary>Intent type that throws on payloads other than 8 bytes.</summary>
    public const byte StrictType = 0x02;

    /// <summary>Number of 0x01 intents that reached the handler.</summary>
    public int RecordCount { get; private set; }

    /// <summary>Payload of the last 0x01 intent.</summary>
    public byte[] LastPayload { get; private set; } = Array.Empty<byte>();

    /// <summary>When true, joins spawn on the terrain surface via CoreGameModule.SpawnPosition.</summary>
    public bool SurfaceSpawn { get; set; }

    /// <summary>Entities spawned for players, in join order.</summary>
    public List<Entity> Spawned { get; } = new List<Entity>();


    /// <summary>Registers the codec and handlers.</summary>
    public void Register(GameServerContext ctx)
    {
        ctx.Codecs.Register(ComponentCodec<ServerGamePos>.Blittable("servergame.pos", 1,
            ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated));
        ctx.PositionOf = e => ctx.Entities.TryGet(e, out ServerGamePos p) ? new Double3(p.X, p.Y, p.Z) : Double3.Zero;
        ctx.SpawnPlayer = join =>
        {
            Entity e = ctx.Entities.Create();
            var at = SurfaceSpawn ? CoreGameModule.SpawnPosition(ctx, join.Name) : ServerGameRig.Spawn;
            ctx.Entities.Add(e, new ServerGamePos { X = at.X, Y = at.Y, Z = at.Z });
            Spawned.Add(e);
            return e;
        };
        ctx.OnIntent(RecordType, (player, payload) =>
        {
            RecordCount++;
            LastPayload = payload.ToArray();
        });
        ctx.OnIntent(StrictType, (player, payload) =>
        {
            if (payload.Length != 8) throw new WireFormatException("strict intent needs 8 bytes");
        });
    }
}
