using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Lighting;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>The rules of the game on one world: what there is, what the tools do, and one undo for all of it. It needs no window.</summary>
public sealed class Village : IVillage
{
    /// <summary>File with the models.</summary>
    public const string PackPath = "content/terraces.rspak";

    private readonly GameWorld _world;
    private int _regions;

    /// <param name="world">The world. Make the village right after it: buildings appear while land is loading.</param>
    /// <param name="land">The land of the world.</param>
    /// <param name="pack">The open file at <see cref="PackPath"/>. It is needed only during this call.</param>
    public Village(GameWorld world, Land land, AssetPack pack)
        : this(world, land, new Buildings(world, pack), undoBytes: 16 * 1024 * 1024) =>
        world.Hosted.RegionLoaded += _ => _regions++;

    /// <summary>The same village for one more player, who has an undo and a stroke of their own.</summary>
    public Village(Village other, int undoBytes)
        : this(other._world, other.Land, other.Buildings, undoBytes)
    {
    }

    private Village(GameWorld world, Land land, Buildings buildings, int undoBytes)
    {
        (_world, Land, Buildings) = (world, land, buildings);
        History = new History(world, buildings, land.Roads, land.Water, undoBytes);
        Works = new Earthworks(world, History, buildings, land.Water, land.Soil);
        Builder = new Builder(world, History, buildings, land.Roads, land.Water, land.Soil);
    }

    public Land Land { get; }
    public Buildings Buildings { get; }
    public History History { get; }
    public Earthworks Works { get; }
    public Builder Builder { get; }
    public Roads Roads => Land.Roads;
    public Water Water => Land.Water;

    // What the app uses. A game that never joins a server needs neither this part nor IVillage.
    public VoxelWorld Voxels => _world.Voxels;
    public ColumnStreamer Columns => _world.Columns;
    public bool HasWater => true;
    public int Version => History.Version + _regions;
    public bool CanUndo => History.CanUndo;
    public Fixed? Level => Works.Working ? Works.Level : null;
    public bool IsLoaded(int x, int z) => _world.Hosted.IsRegionResident(WorldLayout.RegionOfCell(x, z));
    public PickHit Pick(Double3 origin, Double3 direction, double maxDistance) => _world.Pick(origin, direction, maxDistance);
    public Refusal Plan(int kind, int x, int z, int turns, out Building plan) => Builder.Plan(kind, x, z, turns, out plan);
    public void Begin(Tool tool, int x, int z, int size) => Works.Begin(tool, x, z, size);
    public void MoveTo(int x, int z) => Works.MoveTo(x, z);
    public void End() => Works.End();
    public void Place(Source source, int x, int z) => Works.Place(source, x, z);
    public void Build(in Building plan) => Builder.Build(plan);
    public void Remove(in Building building) => Builder.Remove(building);
    public void Undo() => History.Undo();
}
