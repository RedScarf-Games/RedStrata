using System;
using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Client;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Gameplay;
using RedStrata.Lighting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Physics;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>
/// The village of a server. It shows what the server sends and sends what the player does; nothing changes here before the server has
/// changed it. The server does not send water, so there is none.
/// </summary>
public sealed class RemoteVillage : IVillage, IDisposable
{
    /// <summary>The server knows only a little later where the player looks, so the tools stop before the end of the reach.</summary>
    private const double Margin = 16;

    private readonly ByteWriter _message = new(32);
    private readonly QueryView _tiles;
    private readonly Dictionary<(int X, int Z), bool> _shown = [];

    /// <param name="options">From <see cref="Options"/>.</param>
    /// <param name="land">The land that came with the options.</param>
    /// <param name="pack">The open file at <see cref="Village.PackPath"/>. It is needed only during this call.</param>
    public RemoteVillage(RemoteWorldOptions options, Land land, AssetPack pack)
    {
        Land = land;
        World = RemoteWorld.Connect(options);
        Buildings = new Buildings(World.Entities, World.Solids, pack);
        _tiles = World.Entities.Query().With<RoadTile>().Build();
        World.ChunkChanged += _ => Version++;
        World.Solids.Changed += _ => Version++;
        World.SnapshotArrived += Buildings.Refresh;
        World.SnapshotArrived += ShowRoads;
    }

    /// <summary>What a client needs to join.</summary>
    /// <param name="server">Address of the server.</param>
    /// <param name="fingerprint">32 bytes of the key of the server, which it shows when it starts.</param>
    /// <param name="name">Name of the player.</param>
    /// <param name="smooth">The ground has slopes instead of steps. The server refuses the player if its ground is different.</param>
    /// <param name="land">The land for the village.</param>
    public static RemoteWorldOptions Options(NetAddress server, ReadOnlySpan<byte> fingerprint, string name, bool smooth, out Land land)
    {
        var made = land = new Land(smooth);
        made.Materials.Freeze();
        var codecs = new ComponentCodecRegistry();
        Visitor.Register(codecs);
        codecs.Freeze();
        return new RemoteWorldOptions(server, name, new PinnedTrustStore(BclCryptoProvider.Instance, server, fingerprint), Land.Layout,
            made.Materials, seed => GenerationGraph.Create(made, seed, Land.Layout, made.Materials), codecs)
        {
            NetConfig = Visitor.Net,
            ContentHash = made.Key.Hash,
            PoseOf = static (entities, e) => entities.TryGet(e, out Visitor visitor) ? new Pose(visitor.Position, 0) : null,
        };
    }

    public RemoteWorld World { get; }

    /// <summary>The player as the server knows it. Its place is where the player looked when they left the last time.</summary>
    public Visitor Self => World.TryGetSelf(out Entity self) && World.Entities.TryGet(self, out Visitor visitor) ? visitor : default;

    public Land Land { get; }
    public Buildings Buildings { get; }
    public VoxelWorld Voxels => World.Voxels;
    public ColumnStreamer Columns => World.Columns;
    public bool HasWater => false;
    public int Version { get; private set; }
    public bool CanUndo => Self.CanUndo != 0;
    public Fixed? Level { get; private set; }

    /// <summary>Takes what the server sent and tells it where the player looks. Call it once per frame.</summary>
    /// <param name="focus">Null as long as there is no camera.</param>
    public void Update(Double3? focus)
    {
        World.Update(focus);
        if (focus is not { } looked) return;
        for (int due = World.StepsDue(); due > 0; due--)
        {
            _message.Reset();
            Visitor.WriteInput(looked, _message);
            World.SendInput(_message.WrittenSpan);
        }
    }

    public bool IsLoaded(int x, int z) => World.HasChunk(WorldLayout.ChunkOf(x, z));

    /// <summary>As <see cref="GameWorld.Pick"/>, but only as far as the server lets the player work.</summary>
    public PickHit Pick(Double3 origin, Double3 direction, double maxDistance)
    {
        if (!World.Pick(origin, direction, maxDistance, out RaycastHit land, out SolidHit solid)) return default;
        PickHit hit = land.Hit
            ? new PickHit(land.Point, land.Normal, land.Distance, land, default)
            : new PickHit(solid.Point, solid.Normal, solid.Distance, RaycastHit.Miss, solid);
        return InReach(hit.Point) ? hit : default;
    }

    public Refusal Plan(int kind, int x, int z, int turns, out Building plan)
    {
        plan = Building.Around(kind, x, z, turns);
        bool loaded = IsLoaded(plan.X, plan.Z) && IsLoaded(plan.X + plan.Width - 1, plan.Z) && IsLoaded(plan.X, plan.Z + plan.Depth - 1)
            && IsLoaded(plan.X + plan.Width - 1, plan.Z + plan.Depth - 1);
        return loaded && InReach(plan.Position) ? Builder.Check(Voxels, Buildings, Land.Roads, Land.Water, ref plan) : Refusal.NoLand;
    }

    public void Begin(Tool tool, int x, int z, int size)
    {
        if (!Voxels.TryGetSurface(x, z, out Fixed ground, out _)) return;
        if (Send(new Order(Deed.Begin, x, z, (byte)tool, (byte)size))) Level = Earthworks.LevelFor(tool, ground);
    }

    public void MoveTo(int x, int z)
    {
        if (Level is not null && InReach(new Double3(x, 0, z))) Send(new Order(Deed.MoveTo, x, z));
    }

    public void End()
    {
        if (Level is not null && Send(new Order(Deed.End))) Level = null; // If it was not sent, the game calls again in the next frame.
    }

    /// <summary>Does nothing: there is no water.</summary>
    public void Place(Source source, int x, int z)
    {
    }

    // The server makes the plan again, for the column in the middle.
    public void Build(in Building plan) =>
        Send(new Order(Deed.Build, plan.X + ((plan.Width - 1) / 2), plan.Z + ((plan.Depth - 1) / 2), (byte)plan.Kind, (byte)plan.Turns));

    public void Remove(in Building building) => Send(new Order(Deed.Remove, building.X, building.Z));

    public void Undo() => Send(new Order(Deed.Undo));

    /// <summary>Leaves the server.</summary>
    public void Dispose() => World.Dispose();

    private bool InReach(Double3 point)
    {
        Double3 self = Self.Position;
        return (new Double3(point.X, 0, point.Z) - self).LengthSquared <= (Visitor.Reach - Margin) * (Visitor.Reach - Margin);
    }

    /// <summary>False if too much is waiting for the server already.</summary>
    private bool Send(Order order)
    {
        _message.Reset();
        order.Write(_message);
        return World.Send(Order.Intent, _message.WrittenSpan);
    }

    /// <summary>Copies the roads that the server sent. A tile that is no longer sent has no roads, or it is far away.</summary>
    private void ShowRoads()
    {
        foreach ((int, int) tile in _shown.Keys) _shown[tile] = false;
        foreach (var row in _tiles.Each<RoadTile>())
        {
            _shown[(row.C1.X, row.C1.Z)] = true;
            if (Land.Roads.Show(row.C1)) Version++;
        }

        foreach (((int x, int z), bool there) in _shown)
        {
            if (there) continue;
            _shown.Remove((x, z));
            if (Land.Roads.Show(new RoadTile { X = x, Z = z })) Version++;
        }
    }
}
