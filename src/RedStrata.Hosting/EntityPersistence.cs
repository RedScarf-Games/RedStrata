using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;

namespace RedStrata.Hosting;

/// <summary>Outcome of <see cref="EntityPersistence.ReadRegion"/>.</summary>
/// <param name="Entities">Entities created or updated from the payload.</param>
/// <param name="Components">Components applied from the payload.</param>
/// <param name="Skipped">Components skipped (unknown codec or newer version).</param>
public readonly record struct EntityLoadResult(int Entities, int Components, int Skipped);

/// <summary>
/// Saves and loads the persistent entities of one region as a deterministic byte section.
/// Entities are identified by <see cref="PersistentId"/>; only components whose codec has
/// <see cref="ComponentCodecFlags.Persistent"/> are written.
/// </summary>
public static class EntityPersistence
{
    /// <summary>Current section format version.</summary>
    public const ushort FormatVersion = 1;

    /// <summary>Maximum entities accepted in one region section.</summary>
    public const int MaxEntitiesPerRegion = 1 << 16;

    /// <summary>Maximum persistent components accepted on one entity.</summary>
    public const int MaxComponentsPerEntity = 256;

    /// <summary>Maximum bytes of one component payload.</summary>
    public const int MaxComponentBytes = 1 << 20;

    internal const int MaxCodecNameBytes = 64;

    private struct EntityRecord
    {
        public ulong PersistentId;
        public int FirstComponent;
        public int ComponentCount;
    }

    private struct ComponentRecord
    {
        /// <summary>Codec, or -1 for data that is kept under <see cref="Name"/>.</summary>
        public int CodecId;
        public string Name;
        public ushort Version;
        public int Offset;
        public int Length;
    }

    /// <summary>
    /// Writes the persistent entities whose <paramref name="regionOf"/> equals <paramref name="region"/>,
    /// sorted by <see cref="PersistentId"/>.
    /// </summary>
    /// <param name="world">World to read from.</param>
    /// <param name="codecs">Frozen codec registry.</param>
    /// <param name="region">Region to save.</param>
    /// <param name="regionOf">Maps an entity to its region.</param>
    /// <param name="w">Destination writer.</param>
    public static void WriteRegion(EntityWorld world, ComponentCodecRegistry codecs, RegionPos region,
        Func<EntityWorld, Entity, RegionPos> regionOf, ByteWriter w)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(codecs);
        ArgumentNullException.ThrowIfNull(regionOf);
        ArgumentNullException.ThrowIfNull(w);

        WriteMembers(world, codecs, CollectionsMarshal.AsSpan(CollectRegion(world, region, regionOf)), w);
    }

    /// <summary>Writes the given entities as the section of one region, with the data kept for them. Sorts them by id.</summary>
    internal static void WriteMembers(EntityWorld world, ComponentCodecRegistry codecs, Span<(ulong Id, Entity Entity)> members, ByteWriter w,
        UnknownComponents? unknown = null)
    {
        members.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        if (members.Length > MaxEntitiesPerRegion)
            throw new InvalidOperationException($"Region holds {members.Length} persistent entities; limit is {MaxEntitiesPerRegion}.");

        w.WriteU16(FormatVersion);
        w.WriteVarU32((uint)members.Length);
        foreach ((ulong id, Entity entity) in members)
        {
            w.WriteU64(id);
            int countOffset = w.Length;
            w.WriteU32(0);
            int componentCount = 0;
            ReadOnlySpan<UnknownComponent> kept = unknown is null ? default : unknown.Of(entity);
            for (int i = 0; i < codecs.Count; i++)
            {
                IComponentCodec codec = codecs[i];
                if (!IsPersistent(codec) || !codec.Has(world, entity)) continue;
                while (kept.Length > 0 && string.CompareOrdinal(kept[0].Name, codec.Name) < 0) WriteKept(ref kept, w, ref componentCount);
                w.WriteString(codec.Name);
                w.WriteU16(codec.Version);
                int lengthOffset = w.Length;
                w.WriteU32(0);
                int start = w.Length;
                codec.Write(world, entity, w);
                int length = w.Length - start;
                if (length > MaxComponentBytes)
                    throw new InvalidOperationException($"Component '{codec.Name}' serialized to {length} bytes; limit is {MaxComponentBytes}.");
                w.PatchU32(lengthOffset, (uint)length);
                componentCount++;
            }

            while (kept.Length > 0) WriteKept(ref kept, w, ref componentCount);
            if (componentCount > MaxComponentsPerEntity)
                throw new InvalidOperationException($"Entity {id} has {componentCount} persistent components; limit is {MaxComponentsPerEntity}.");
            w.PatchU32(countOffset, (uint)componentCount);
        }
    }

    private static void WriteKept(ref ReadOnlySpan<UnknownComponent> kept, ByteWriter w, ref int count)
    {
        w.WriteString(kept[0].Name);
        w.WriteU16(kept[0].Version);
        w.WriteU32((uint)kept[0].Data.Length);
        w.WriteBytes(kept[0].Data);
        kept = kept[1..];
        count++;
    }

    /// <summary>
    /// Reads a region section and applies it to <paramref name="world"/>. The whole section is validated
    /// before the world is mutated, and a codec that throws undoes the call, so a failed read leaves the world unchanged.
    /// Without <paramref name="unknown"/>, components with unknown codecs or newer versions are skipped and reported in
    /// <paramref name="diagnostics"/>.
    /// </summary>
    /// <param name="r">Reader positioned at the section; advanced past the section on success.</param>
    /// <param name="world">Target world.</param>
    /// <param name="codecs">Frozen codec registry.</param>
    /// <param name="diagnostics">Optional list receiving human-readable skip messages.</param>
    /// <param name="restored">Optional list receiving the ids of the entities created from the section.</param>
    /// <param name="unknown">
    /// Receives the components without a codec that saves them, so that nothing is lost when the region is written again. A
    /// component of a newer version is an error then.
    /// </param>
    /// <returns>Counts of applied and skipped data.</returns>
    /// <exception cref="WireFormatException">The section is malformed.</exception>
    public static EntityLoadResult ReadRegion(ref ByteReader r, EntityWorld world, ComponentCodecRegistry codecs,
        List<string>? diagnostics, List<ulong>? restored = null, UnknownComponents? unknown = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(codecs);

        // Pass 1: parse and validate everything into scratch records. No world mutation.
        ReadOnlySpan<byte> all = r.RemainingSpan;
        int basePos = r.Position;
        var entities = new List<EntityRecord>();
        var components = new List<ComponentRecord>();
        var messages = new List<string>();
        int skipped = 0;

        ushort format = r.ReadU16();
        if (format != FormatVersion)
            throw new WireFormatException($"Unsupported entity section format {format}.");
        int entityCount = r.ReadCount(MaxEntitiesPerRegion);
        for (int e = 0; e < entityCount; e++)
        {
            var record = new EntityRecord { PersistentId = r.ReadU64(), FirstComponent = components.Count };
            uint countRaw = r.ReadU32();
            if (countRaw > MaxComponentsPerEntity)
                throw new WireFormatException($"Entity {record.PersistentId} component count {countRaw} exceeds limit.");
            int count = (int)countRaw;
            for (int c = 0; c < count; c++)
            {
                string name = r.ReadString(MaxCodecNameBytes);
                ushort version = r.ReadU16();
                uint length = r.ReadU32();
                if (length > MaxComponentBytes) throw new WireFormatException($"Component '{name}' length {length} exceeds limit.");
                int offset = r.Position - basePos;
                r.Skip((int)length);

                bool known = codecs.TryGetId(name, out int id);
                if (unknown is not null && (!known || !IsPersistent(codecs[id])))
                {
                    components.Add(new ComponentRecord { CodecId = -1, Name = name, Version = version, Offset = offset, Length = (int)length });
                    continue;
                }

                if (!known)
                {
                    skipped++;
                    messages.Add($"Skipped component '{name}' for entity {record.PersistentId}: unknown codec.");
                    continue;
                }
                if (version > codecs[id].Version)
                {
                    if (unknown is not null) throw new WireFormatException($"Component '{name}' version {version} is newer than {codecs[id].Version}.");
                    skipped++;
                    messages.Add($"Skipped component '{name}' for entity {record.PersistentId}: version {version} is newer than {codecs[id].Version}.");
                    continue;
                }
                components.Add(new ComponentRecord { CodecId = id, Name = name, Version = version, Offset = offset, Length = (int)length });
            }
            record.ComponentCount = components.Count - record.FirstComponent;
            entities.Add(record);
        }

        // Pass 2: apply. Codec reads run on validated payload slices.
        // A PersistentId already live in the world (a stale region copy loaded while the entity is
        // online, or a repeated id inside this payload) keeps the live entity; the record is skipped.
        int applied = 0;
        var created = new List<Entity>();
        for (int i = 0; i < entities.Count; i++)
        {
            EntityRecord record = entities[i];
            if (world.TryGetByPersistentId(record.PersistentId, out _))
            {
                skipped++;
                messages.Add($"Skipped entity {record.PersistentId}: PersistentId already in use by a live entity.");
                continue;
            }
            Entity entity = ResolveEntity(world, record.PersistentId);
            created.Add(entity);
            for (int c = 0; c < codecs.Count; c++)
            {
                IComponentCodec codec = codecs[c];
                if (IsPersistent(codec) && codec.Has(world, entity)) codec.Remove(world, entity);
            }
            // A NetId already held by a live entity makes EntityWorld.Add throw. The entity is new
            // here, so the record is rolled back by destroying it and skipped (NetId is not
            // persisted with a fresh value; the live entity keeps its identity).
            int recordApplied = 0;
            try
            {
                for (int c = record.FirstComponent; c < record.FirstComponent + record.ComponentCount; c++)
                {
                    ComponentRecord comp = components[c];
                    if (comp.CodecId < 0)
                    {
                        unknown!.Keep(entity, new UnknownComponent(comp.Name, comp.Version, all.Slice(comp.Offset, comp.Length).ToArray()));
                        continue;
                    }

                    var slice = new ByteReader(all.Slice(comp.Offset, comp.Length));
                    codecs[comp.CodecId].Read(world, entity, ref slice, comp.Version);
                    recordApplied++;
                }
            }
            catch (InvalidOperationException ex) when (IsNetIdCollision(ex))
            {
                world.Destroy(entity);
                created.RemoveAt(created.Count - 1);
                skipped++;
                messages.Add($"Skipped entity {record.PersistentId}: NetId already in use by a live entity.");
                continue;
            }
            catch
            {
                foreach (Entity undo in created)
                {
                    if (world.IsAlive(undo)) world.Destroy(undo);
                }

                throw;
            }
            applied += recordApplied;
        }

        if (diagnostics != null) diagnostics.AddRange(messages);
        if (restored != null)
        {
            foreach (Entity entity in created) restored.Add(world.Get<PersistentId>(entity).Value);
        }

        return new EntityLoadResult(entities.Count, applied, skipped);
    }

    /// <summary>Counts the persistent entities currently owned by <paramref name="region"/>.</summary>
    public static int CountRegion(EntityWorld world, RegionPos region, Func<EntityWorld, Entity, RegionPos> regionOf)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(regionOf);
        return CollectRegion(world, region, regionOf).Count;
    }

    /// <summary>Destroys every entity with a <see cref="PersistentId"/> whose region equals <paramref name="region"/>.</summary>
    /// <param name="world">World to modify.</param>
    /// <param name="region">Region whose entities are removed.</param>
    /// <param name="regionOf">Maps an entity to its region.</param>
    public static void RemoveRegionEntities(EntityWorld world, RegionPos region, Func<EntityWorld, Entity, RegionPos> regionOf)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(regionOf);
        List<(ulong Id, Entity Entity)> members = CollectRegion(world, region, regionOf);
        foreach ((ulong _, Entity entity) in members) world.Destroy(entity);
    }

    private static List<(ulong Id, Entity Entity)> CollectRegion(EntityWorld world, RegionPos region,
        Func<EntityWorld, Entity, RegionPos> regionOf)
    {
        var result = new List<(ulong Id, Entity Entity)>();
        foreach (var row in world.Query().Read<PersistentId>().Build().Each<PersistentId>())
        {
            Entity entity = row.Entity;
            if (regionOf(world, entity).Equals(region))
                result.Add((world.Get<PersistentId>(entity).Value, entity));
        }
        return result;
    }

    private static Entity ResolveEntity(EntityWorld world, ulong persistentId)
    {
        if (world.TryGetByPersistentId(persistentId, out Entity existing)) return existing;
        Entity created = world.Create();
        world.Add(created, new PersistentId(persistentId));
        return created;
    }

    private static bool IsPersistent(IComponentCodec codec) => (codec.Flags & ComponentCodecFlags.Persistent) != 0;

    /// <summary>True for the NetId uniqueness failure raised by <see cref="EntityWorld"/> when a value is already mapped.</summary>
    private static bool IsNetIdCollision(InvalidOperationException ex) =>
        ex.Message.StartsWith("NetId ", StringComparison.Ordinal) && ex.Message.EndsWith("is already in use.", StringComparison.Ordinal);
}
