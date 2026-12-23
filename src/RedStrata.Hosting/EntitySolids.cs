using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Physics;
using RedStrata.World;

namespace RedStrata.Hosting;

/// <summary>Gives the boxes of an entity in world coordinates. None: the entity is not solid.</summary>
/// <param name="entity">The entity.</param>
/// <param name="component">Its component.</param>
/// <param name="boxes">Takes the boxes, at most <see cref="SolidSet.MaxBoxes"/>. Empty at the call.</param>
public delegate void SolidBoxes<T>(Entity entity, in T component, List<Aabb> boxes)
    where T : unmanaged;

/// <summary>
/// Keeps an object in <see cref="HostedWorld.Solids"/> for each entity with a component, for example a building. It follows the
/// regions by itself. After the game made, changed or destroyed such an entity, it calls <see cref="Update"/>. For the world of a
/// server that a client sees, use the constructor without a <see cref="HostedWorld"/> and <see cref="Refresh"/>.
/// </summary>
/// <remarks>
/// Create it before the first region is loaded, and handle <see cref="HostedWorld.RegionLoaded"/> after that, then the solids of a
/// region are there in the handler. The tag of the objects is the <see cref="PersistentId"/>, or 0 without one. For the thread that
/// owns the world.
/// </remarks>
public sealed class EntitySolids<T>
    where T : unmanaged
{
    private readonly EntityWorld _entities;
    private readonly SolidSet _solids;
    private readonly SolidBoxes<T> _boxesOf;
    private readonly QueryView _all;
    private readonly Dictionary<Entity, int> _solidOf = new();
    private readonly Dictionary<int, Entity> _entityOf = new();
    private readonly List<Aabb> _boxes = new();
    private readonly Dictionary<Entity, T> _known = new();

    /// <summary>Adds the entities that are there already and follows the world from now on.</summary>
    public EntitySolids(HostedWorld world, SolidBoxes<T> boxesOf)
        : this((world ?? throw new ArgumentNullException(nameof(world))).Entities, world.Solids, boxesOf)
    {
        world.RegionLoaded += _ => AddNew();
        world.RegionUnloaded += _ => RemoveDead();
        AddNew();
    }

    /// <summary>
    /// Follows entities that something else writes, by <see cref="Refresh"/>. For a client:
    /// <c>remote.SnapshotArrived += new EntitySolids&lt;House&gt;(remote.Entities, remote.Solids, BoxesOf).Refresh;</c>
    /// </summary>
    public EntitySolids(EntityWorld entities, SolidSet solids, SolidBoxes<T> boxesOf)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(solids);
        ArgumentNullException.ThrowIfNull(boxesOf);
        _entities = entities;
        _solids = solids;
        _boxesOf = boxesOf;
        _all = entities.Query().With<T>().Build();
    }

    /// <summary>
    /// Finds the entities that are new, have another component value than at the last call, or are gone, and brings their objects up to
    /// date. The boxes come from what a server sent, so give none for a place where no object can be.
    /// </summary>
    public void Refresh()
    {
        foreach (var row in _all.Each<T>())
        {
            if (_known.TryGetValue(row.Entity, out T known) && Bytes(in known).SequenceEqual(Bytes(in row.C1))) continue;
            Update(row.Entity);
            _known[row.Entity] = row.C1; // last, so that boxes that are refused are asked for again
        }

        foreach (Entity entity in _known.Keys)
        {
            if (!_entities.TryGet(entity, out T _) && _known.Remove(entity)) Update(entity);
        }

        static ReadOnlySpan<byte> Bytes(in T value) => MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value));
    }

    /// <summary>Brings the object of an entity up to date. Also for an entity that was destroyed or lost the component.</summary>
    /// <exception cref="ArgumentException">The boxes are none that <see cref="SolidSet.Add"/> takes. The old object stays.</exception>
    public void Update(Entity entity)
    {
        int solid = 0;
        if (_entities.TryGet(entity, out T component))
        {
            _boxes.Clear();
            _boxesOf(entity, in component, _boxes);
            if (_boxes.Count != 0)
            {
                long tag = _entities.TryGet(entity, out PersistentId id) ? (long)id.Value : 0;
                solid = _solids.Add(CollectionsMarshal.AsSpan(_boxes), tag);
            }
        }

        if (_solidOf.Remove(entity, out int old)) Drop(old);
        if (solid == 0) return;
        _solidOf.Add(entity, solid);
        _entityOf.Add(solid, entity);
    }

    /// <summary>The entity of an object, for example of <see cref="SolidHit.Id"/>. False for an object that is not from here.</summary>
    public bool TryGetEntity(int solid, out Entity entity) => _entityOf.TryGetValue(solid, out entity);

    private void AddNew()
    {
        foreach (var row in _all.Each<T>())
        {
            if (!_solidOf.ContainsKey(row.Entity)) Update(row.Entity);
        }
    }

    private void RemoveDead()
    {
        foreach ((Entity entity, int solid) in _solidOf)
        {
            if (!_entities.IsAlive(entity) && _solidOf.Remove(entity)) Drop(solid);
        }
    }

    private void Drop(int solid)
    {
        _entityOf.Remove(solid);
        _solids.Remove(solid);
    }
}
