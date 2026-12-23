using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Lighting;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>
/// The village as the player sees and changes it: in a world of the own game, <see cref="Village"/>, or in the world of a server,
/// <see cref="RemoteVillage"/>. There a change shows when the server has made it.
/// </summary>
public interface IVillage
{
    Land Land { get; }
    Buildings Buildings { get; }
    VoxelWorld Voxels { get; }
    ColumnStreamer Columns { get; }

    /// <summary>There are springs and drains.</summary>
    bool HasWater { get; }

    /// <summary>Counts up with every change that can be seen, except of water.</summary>
    int Version { get; }

    bool CanUndo { get; }

    /// <summary>Height that the stroke brings the land to; null while there is no stroke.</summary>
    Fixed? Level { get; }

    bool IsLoaded(int x, int z);

    /// <summary>The first thing along a ray that the tools can work on.</summary>
    PickHit Pick(Double3 origin, Double3 direction, double maxDistance);

    /// <inheritdoc cref="Builder.Plan"/>
    Refusal Plan(int kind, int x, int z, int turns, out Building plan);

    /// <inheritdoc cref="Earthworks.Begin"/>
    void Begin(Tool tool, int x, int z, int size);

    /// <inheritdoc cref="Earthworks.MoveTo"/>
    void MoveTo(int x, int z);

    /// <inheritdoc cref="Earthworks.End"/>
    void End();

    /// <inheritdoc cref="Earthworks.Place"/>
    void Place(Source source, int x, int z);

    void Build(in Building plan);

    void Remove(in Building building);

    void Undo();
}
