using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;

namespace RedStrata.Hosting;

/// <summary>
/// One pass over the persistent entities: which region each belongs to, and which regions must be written together. An
/// entity that walked from region S to region T ties the two. S written alone loses it. T written alone leaves an old copy
/// in S that would win if S is loaded first. So S and T, and all regions tied to them, share a commit: a group.
/// </summary>
internal sealed class EntityScan
{
    /// <summary>
    /// Stands for the region of an entity that the game cannot place. It is never in memory, so nothing in its group is
    /// written and the stored state of the entity stays.
    /// </summary>
    public static readonly RegionPos Nowhere = new(int.MinValue, int.MinValue);

    private readonly Dictionary<RegionPos, List<(ulong Id, Entity Entity)>> _members = new();

    /// <summary>For each tied region another one of its group, or itself for the one that stands for the group.</summary>
    private readonly Dictionary<RegionPos, RegionPos> _parent = new();

    /// <summary>Regions that share their commit with another one.</summary>
    public Dictionary<RegionPos, RegionPos>.KeyCollection TiedRegions => _parent.Keys;

    /// <summary>Forgets the last pass and reads all entities again.</summary>
    /// <param name="world">Entities to read.</param>
    /// <param name="regionOf">Region of an entity. Must not throw.</param>
    /// <param name="storedIn">The region whose file holds each entity, for those that were written.</param>
    public void Read(EntityWorld world, Func<EntityWorld, Entity, RegionPos> regionOf, Dictionary<ulong, RegionPos> storedIn)
    {
        _parent.Clear();
        foreach ((RegionPos pos, List<(ulong, Entity)> members) in _members)
        {
            if (members.Count == 0) _members.Remove(pos); // empty since the last pass
            else members.Clear();
        }

        RegionPos last = default;
        List<(ulong, Entity)>? into = null;
        foreach (var row in world.Query().Read<PersistentId>().Build().Each<PersistentId>())
        {
            Entity entity = row.Entity;
            ulong id = row.C1.Value;
            RegionPos region = regionOf(world, entity);
            if (into is null || region != last)
            {
                if (!_members.TryGetValue(region, out into)) _members.Add(region, into = new List<(ulong, Entity)>());
                last = region;
            }

            into.Add((id, entity));
            if (storedIn.TryGetValue(id, out RegionPos stored) && stored != region) Tie(stored, region);
        }
    }

    /// <summary>The entities of a region, in no particular order.</summary>
    public Span<(ulong Id, Entity Entity)> MembersOf(RegionPos region) =>
        _members.TryGetValue(region, out List<(ulong Id, Entity Entity)>? members) ? CollectionsMarshal.AsSpan(members) : default;

    /// <summary>Adds every region with an entity, also <see cref="Nowhere"/>.</summary>
    public void CopyRegions(HashSet<RegionPos> into)
    {
        foreach ((RegionPos pos, List<(ulong, Entity)> members) in _members)
        {
            if (members.Count > 0) into.Add(pos);
        }
    }

    /// <summary>True when the region shares its commit with another one.</summary>
    public bool IsTied(RegionPos region) => _parent.ContainsKey(region);

    /// <summary>The region that stands for the group of <paramref name="region"/>: the same one for all its members.</summary>
    public RegionPos GroupOf(RegionPos region)
    {
        if (!_parent.TryGetValue(region, out RegionPos parent)) return region;
        while (parent != region)
        {
            RegionPos next = _parent[parent];
            _parent[region] = next; // halves the path
            region = parent;
            parent = next;
        }

        return region;
    }

    /// <summary>Adds the region and all that must be written with it.</summary>
    public void CopyGroup(RegionPos region, HashSet<RegionPos> into)
    {
        into.Add(region);
        if (!IsTied(region)) return;
        RegionPos group = GroupOf(region);
        foreach (RegionPos other in _parent.Keys)
        {
            if (GroupOf(other) == group) into.Add(other);
        }
    }

    private void Tie(RegionPos a, RegionPos b)
    {
        _parent.TryAdd(a, a);
        _parent.TryAdd(b, b);
        _parent[GroupOf(a)] = GroupOf(b);
    }
}
