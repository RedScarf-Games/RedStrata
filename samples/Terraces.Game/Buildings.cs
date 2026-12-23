using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Gameplay;
using RedStrata.Hosting;
using RedStrata.Physics;
using RedStrata.World;

namespace Terraces;

/// <summary>
/// The buildings of the loaded land. Each is an entity, which is saved with the region of its lowest column, and a solid object.
/// </summary>
public sealed class Buildings
{
    private readonly EntityWorld _entities;
    private readonly SolidSet _solids;
    private readonly QueryView _all;
    private readonly Aabb[][] _boxes;
    private readonly EntitySolids<Building> _solidOf;

    /// <param name="world">The world, before its first region is loaded.</param>
    /// <param name="pack">Has the models of all kinds.</param>
    public Buildings(GameWorld world, AssetPack pack)
        : this(world.Hosted.Entities, world.Hosted.Solids, pack) =>
        _solidOf = new EntitySolids<Building>(world.Hosted, AddBoxes); // This one follows the regions by itself.

    /// <summary>For the entities of a server. Call <see cref="Refresh"/> when they have changed.</summary>
    internal Buildings(EntityWorld entities, SolidSet solids, AssetPack pack)
    {
        _entities = entities;
        _solids = solids;
        _solidOf = new EntitySolids<Building>(entities, solids, AddBoxes);
        _all = _entities.Query().With<Building>().Build();
        _boxes = BuildingKind.All.ToArray().Select(kind => pack.LoadMesh(kind.Model).Solids.ToArray()).ToArray();
    }

    /// <summary>Registers what is saved and sent of an entity.</summary>
    public static void Register(ComponentCodecRegistry codecs) => codecs.Register(new ComponentCodec<Building>("terraces:building", 1,
        ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated, Building.Write, Building.Read));

    /// <summary>The region that an entity is saved with.</summary>
    public static RegionPos RegionOf(EntityWorld entities, Entity entity)
    {
        Building building = entities.Get<Building>(entity);
        return WorldLayout.RegionOfCell(building.X, building.Z);
    }

    /// <summary>No building stands on a rectangle of columns. It knows only buildings whose region is loaded.</summary>
    public bool IsFree(int x, int z, int width, int depth)
    {
        const double above = 64; // Buildings may be higher than the land can be.
        return _solids.Overlap(new Aabb(new(x, Land.Layout.MinY, z), new(x + width, Land.Layout.MaxY + above, z + depth)), []) == 0;
    }

    /// <summary>The building that a ray has hit.</summary>
    public bool TryGet(in PickHit hit, out Building building)
    {
        building = default;
        return _solidOf.TryGetEntity(hit.Solid.Id, out Entity entity) && _entities.TryGet(entity, out building);
    }

    /// <summary>The building with a number.</summary>
    public bool TryGet(ulong id, out Building building)
    {
        building = default;
        return _entities.TryGetByPersistentId(id, out Entity entity) && _entities.TryGet(entity, out building);
    }

    /// <summary>Adds the buildings of each kind to its list.</summary>
    public void Collect(ReadOnlySpan<List<Building>> byKind)
    {
        foreach (var row in _all.Each<Building>()) byKind[row.C1.Kind].Add(row.C1);
    }

    /// <summary>All buildings, in no order.</summary>
    public List<Building> ToList()
    {
        var list = new List<Building>();
        foreach (var row in _all.Each<Building>()) list.Add(row.C1);
        return list;
    }

    internal void Refresh() => _solidOf.Refresh();

    internal void Add(in Building building)
    {
        Entity entity = _entities.Create();
        _entities.Add(entity, new PersistentId(building.Id));
        _entities.Add(entity, building);
        _solidOf.Update(entity);
    }

    internal void Remove(in Building building)
    {
        if (!_entities.TryGetByPersistentId(building.Id, out Entity entity)) return;
        _entities.Destroy(entity);
        _solidOf.Update(entity);
    }

    private void AddBoxes(Entity entity, in Building building, List<Aabb> boxes)
    {
        if (building.Position.LengthSquared > 1e14) return; // Only a bad server sends this. The boxes would not fit into the world.
        Aabb[] model = _boxes[building.Kind];
        CollectionsMarshal.SetCount(boxes, model.Length);
        SolidSet.Turn(model, building.Turns, building.Position, CollectionsMarshal.AsSpan(boxes));
    }
}
