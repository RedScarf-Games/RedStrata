using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Simulation;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Mcp;

/// <summary>
/// Access surface the world, entity, simulation and server MCP tools need from a running host.
/// Implementations must be called on the host thread; the tools request that via runOnHostThread.
/// </summary>
public interface IWorldToolHost
{
    /// <summary>Voxel world being served.</summary>
    VoxelWorld Voxels { get; }

    /// <summary>Simulation driving the world; used for system listing and pause/step control.</summary>
    SimulationHost Simulation { get; }

    /// <summary>Entity world (same instance the simulation uses).</summary>
    EntityWorld Entities { get; }

    /// <summary>Registered component codecs; component names resolve through this registry.</summary>
    ComponentCodecRegistry Codecs { get; }

    /// <summary>Returns the world position of an entity, or false when it has none.</summary>
    bool TryGetPosition(Entity entity, out Double3 position);

    /// <summary>Fills <paramref name="output"/> with the region positions the host knows about.</summary>
    void CopyRegions(List<RegionPos> output);

    /// <summary>Persists all dirty state (calls the host's SaveAll).</summary>
    void SaveAll();

    /// <summary>Connected players, or null when the host does not offer server.players.</summary>
    IReadOnlyList<PlayerInfo>? Players { get; }
}
