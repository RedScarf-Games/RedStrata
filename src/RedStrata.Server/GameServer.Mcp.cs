using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Server.Mcp;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server;

public sealed partial class GameServer : IWorldToolHost
{
    /// <inheritdoc />
    public VoxelWorld Voxels => _world.Voxels;

    /// <inheritdoc />
    public SimulationHost Simulation => _world.Simulation;

    /// <inheritdoc />
    public EntityWorld Entities => _world.Entities;

    /// <inheritdoc />
    public ComponentCodecRegistry Codecs => _codecs;

    /// <inheritdoc />
    public bool TryGetPosition(Entity entity, out Double3 position)
    {
        if (!_world.Entities.IsAlive(entity))
        {
            position = Double3.Zero;
            return false;
        }
        position = _ctx.PositionOf(entity);
        return true;
    }

    /// <inheritdoc />
    public void CopyRegions(List<RegionPos> output) => _world.CopyResidentRegions(output);

    /// <summary>Saves every player and the world. Everything is tried, whatever fails.</summary>
    /// <exception cref="WorldSaveException">Something was not saved; the message says what. It stays in memory for the next save.</exception>
    public void SaveAll()
    {
        if (!TrySave(out WorldSaveException? error)) throw error!;
    }

    /// <inheritdoc />
    public IReadOnlyList<PlayerInfo>? Players
    {
        get
        {
            var list = new List<PlayerInfo>(_admitter.Count);
            foreach (var conn in _admitter.Connections)
            {
                if (!_admitter.TryGetName(conn, out string name) || !_admitter.TryGetEntity(conn, out Entity e)) continue;
                uint netId = _world.Entities.Has<NetId>(e) ? _world.Entities.Get<NetId>(e).Value : 0;
                list.Add(new PlayerInfo(name, netId, _ctx.PositionOf(e)));
            }
            return list;
        }
    }
}
