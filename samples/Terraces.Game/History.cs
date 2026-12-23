using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.World;

namespace Terraces;

/// <summary>
/// Every change of the player goes through here, so that one undo takes back all that belongs to it: the land, the roads, the
/// buildings, the springs and drains. Water that has run stays where it is. An action is what lies between <see cref="Begin"/> and <see cref="End"/>.
/// On a server each player has one, so what somebody else has built since stays.
/// </summary>
public sealed class History(GameWorld world, Buildings buildings, Roads roads, Water water, int maxBytes)
{
    private readonly LandUndo _undo = new(world, maxBytes);

    public bool CanUndo => _undo.CanUndo;

    /// <summary>Counts up with every change.</summary>
    public int Version { get; private set; }

    public void Begin() => _undo.Begin();

    public void End() => _undo.End();

    /// <summary>Brings a column to a height. Nothing happens if the land is not loaded.</summary>
    public void SetSurface(int x, int z, Fixed level, MaterialId fill)
    {
        if (!world.Voxels.TryGetSurface(x, z, out Fixed ground, out _) || ground == level || !_undo.Remember(x, z)) return;
        world.Voxels.SetSurface(x, z, level, fill);
        Version++;
    }

    public void SetRoad(int x, int z, bool road)
    {
        if (!roads.Set(x, z, road)) return;
        _undo.Also(x, z, () => _ = buildings.IsFree(x, z, 1, 1) && roads.Set(x, z, !road));
        Version++;
    }

    public void SetSource(int x, int z, Source source)
    {
        Source before = water.SourceAt(x, z);
        if (!water.SetSource(x, z, source)) return;
        _undo.Also(x, z, () => water.SetSource(x, z, before));
        Version++;
    }

    public void Build(Building building)
    {
        buildings.Add(building);
        _undo.Also(building.X, building.Z, () => buildings.Remove(building));
        Version++;
    }

    public void Remove(Building building)
    {
        buildings.Remove(building);
        _undo.Also(building.X, building.Z, () =>
        {
            if (buildings.IsFree(building.X, building.Z, building.Width, building.Depth)) buildings.Add(building);
        });
        Version++;
    }

    /// <summary>Takes back the last action. False with nothing changed if there is none or a part of its land cannot be loaded now.</summary>
    public bool Undo()
    {
        if (!_undo.Undo((x, z) => buildings.IsFree(x, z, 1, 1), out _)) return false; // Somebody else may have built there since.
        Version++;
        return true;
    }
}
