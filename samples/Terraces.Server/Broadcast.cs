using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Server;

namespace Terraces.Server;

/// <summary>Lets the clients see what is on the land beside the players: the buildings and the roads.</summary>
public sealed class Broadcast
{
    private readonly GameServerContext _server;
    private readonly Roads _roads;
    private readonly Dictionary<RegionPos, (int Version, Entity?[] Tiles)> _regions = [];

    public Broadcast(GameServerContext server, Roads roads)
    {
        _server = server;
        _roads = roads;
        server.ReplicateAll<Building>();
        server.ReplicateAll<RoadTile>();
        server.PositionOf = PositionOf;
        server.World.RegionUnloaded += Forget;
    }

    /// <summary>Makes the road tiles follow the roads. Call it once per tick, after all changes.</summary>
    public void Update()
    {
        foreach (RegionPos region in _roads.Regions)
        {
            int version = _roads.VersionOf(region);
            if (!_regions.TryGetValue(region, out var sent)) sent = (0, new Entity?[4]);
            if (sent.Version == version) continue;
            _regions[region] = (version, sent.Tiles);
            for (int i = 0; i < 4; i++) Send(ref sent.Tiles[i], RoadTile.Of(_roads, (region.X * 2) + (i & 1), (region.Z * 2) + (i >> 1)));
        }
    }

    private void Send(ref Entity? entity, in RoadTile tile)
    {
        if (entity is { } known)
        {
            _server.Entities.Set(known, tile);
        }
        else if (!tile.IsEmpty)
        {
            Entity made = _server.Entities.Create();
            _server.Entities.Add(made, tile);
            entity = made;
        }
    }

    private void Forget(RegionPos region)
    {
        if (!_regions.Remove(region, out var sent)) return;
        foreach (Entity? tile in sent.Tiles)
        {
            if (tile is { } entity) _server.Entities.Destroy(entity);
        }
    }

    /// <summary>Where an entity is, at height 0: only the way over the land counts.</summary>
    private Double3 PositionOf(Entity entity)
    {
        if (_server.Entities.TryGet(entity, out Visitor visitor)) return visitor.Position;
        if (_server.Entities.TryGet(entity, out Building building)) return new Double3(building.Position.X, 0, building.Position.Z);
        return _server.Entities.TryGet(entity, out RoadTile tile) ? tile.Position : default;
    }
}
