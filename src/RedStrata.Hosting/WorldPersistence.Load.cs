using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>Region load paths of <see cref="WorldPersistence"/>.</summary>
public sealed partial class WorldPersistence
{
    /// <summary>
    /// Loads one region's chunks and game data and returns the raw entity section bytes, if any.
    /// On failure the region is unloaded again and <see cref="RegionLoadOutcome.Failed"/> is returned.
    /// </summary>
    public RegionLoad LoadRegion(RegionPos region) => Load(region, null, null, null, new List<ulong>(), null);

    /// <summary>
    /// Loads a region's chunks and applies its entity section to <paramref name="entities"/>, then its game data.
    /// If one of them throws, the entities it created are removed (others are kept) and the
    /// chunks are unloaded again, so the region is left absent and <see cref="RegionLoadOutcome.Failed"/> is returned.
    /// </summary>
    /// <remarks>
    /// <see cref="EntityLoadResult.Skipped"/> &gt; 0 is tolerated (an entity whose id is in use, or, without
    /// <paramref name="unknown"/>, a component without a codec) and does not fail the load.
    /// </remarks>
    /// <param name="region">Region to load.</param>
    /// <param name="entities">Entity world receiving persistent entities.</param>
    /// <param name="codecs">Codec registry used to decode components.</param>
    /// <param name="diagnostics">Optional list receiving skip diagnostics.</param>
    /// <param name="restored">Optional list receiving the ids of the entities created from the region.</param>
    /// <param name="unknown">Receives the components that no codec knows.</param>
    public RegionLoad LoadRegion(RegionPos region, EntityWorld entities, ComponentCodecRegistry codecs,
        List<string>? diagnostics = null, List<ulong>? restored = null, UnknownComponents? unknown = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(codecs);
        return Load(region, entities, codecs, diagnostics, restored ?? new List<ulong>(), unknown);
    }

    private RegionLoad Load(RegionPos region, EntityWorld? entities, ComponentCodecRegistry? codecs, List<string>? diagnostics,
        List<ulong> restored, UnknownComponents? unknown)
    {
        RegionReadStatus status = _directory.ReadRegion(region, out byte[]? payload);
        if (status == RegionReadStatus.NotPresent)
        {
            return new RegionLoad(RegionLoadOutcome.NotPresent, 0, null);
        }

        if (status == RegionReadStatus.IoError)
        {
            return new RegionLoad(RegionLoadOutcome.IoError, 0, null);
        }

        if (status != RegionReadStatus.Ok || payload is null)
        {
            return new RegionLoad(RegionLoadOutcome.Failed, 0, null);
        }

        int before = restored.Count;
        bool gameDataRead = false;
        try
        {
            Section[] sections = SectionReader.Parse(payload);
            byte[]? entitySection = null;
            byte[]? fluids = null;
            byte[]? gameData = null;
            int chunks = 0;
            foreach (Section section in sections)
            {
                if (section.Id == ChunksSectionId)
                {
                    chunks = InstallChunks(region, _migrations.Upgrade(section, ChunksSectionVersion));
                }
                else if (section.Id == EntitiesSectionId)
                {
                    entitySection = _migrations.Upgrade(section, EntitiesSectionVersion);
                }
                else if (section.Id == FluidsSectionId)
                {
                    fluids = _migrations.Upgrade(section, FluidSerializer.FormatVersion);
                }
                else if (section.Id == GameDataSectionId)
                {
                    gameData = _migrations.Upgrade(section, RegionDataSet.SectionVersion);
                }
                else
                {
                    throw new WireFormatException("Unknown section " + section.Id + ".");
                }
            }

            if (fluids is not null) _storedFluids[region] = (fluids, FluidSerializer.Read(fluids, region, _world, _ids));
            var load = new RegionLoad(RegionLoadOutcome.Loaded, chunks, entities is null ? entitySection : null, payload.Length, entitySection is not null)
            {
                Entities = EntityMark.Of(entitySection),
                HasGameData = gameData is not null,
            };
            if (entities is not null && entitySection is not null)
            {
                var r = new ByteReader(entitySection);
                EntityPersistence.ReadRegion(ref r, entities, codecs!, diagnostics, restored, unknown);
                r.ExpectEnd();
            }

            if (gameData is not null) GameData.Read(region, gameData, ref gameDataRead);
            return load;
        }
        catch (Exception ex) when (IsPayloadError(ex))
        {
            // A codec that throws leaves no entity, but later errors are noticed after all of them were created.
            for (int i = before; i < restored.Count; i++)
            {
                if (entities!.TryGetByPersistentId(restored[i], out Entity entity)) entities.Destroy(entity);
            }

            restored.RemoveRange(before, restored.Count - before);
            Forget(region);
            _world.UnloadRegion(region);
            return new RegionLoad(RegionLoadOutcome.Failed, 0, null, Error: ex) { HasGameData = gameDataRead };
        }
    }

    /// <summary>The bytes are decoded by code of the game as well, so any exception means that they cannot be used.</summary>
    private static bool IsPayloadError(Exception ex) => ex is not OutOfMemoryException;

    private static byte[] UpgradeChunks(ReadOnlySpan<byte> section, int lowestSection)
    {
        var r = new ByteReader(section);
        using var w = new ByteWriter(section.Length + 1024);
        int count = r.ReadCount(MaxChunksPerRegion);
        w.WriteVarU32((uint)count);
        for (int i = 0; i < count; i++)
        {
            w.WriteI32(r.ReadI32());
            w.WriteI32(r.ReadI32());
            w.WriteBlob(ChunkUpgrade.FromVersion1(r.ReadBlob(MaxChunkBlobBytes), lowestSection));
        }

        r.ExpectEnd();
        return w.ToArray();
    }

    private int InstallChunks(RegionPos region, byte[] section)
    {
        var r = new ByteReader(section);
        int count = r.ReadCount(MaxChunksPerRegion);
        int installed = 0;
        for (int i = 0; i < count; i++)
        {
            var pos = new ChunkPos(r.ReadI32(), r.ReadI32());
            if (WorldLayout.RegionOfChunk(pos) != region)
            {
                throw new WireFormatException("Chunk " + pos + " does not belong to region " + region + ".");
            }

            ReadOnlySpan<byte> blob = r.ReadBlob(MaxChunkBlobBytes);
            var inner = new ByteReader(blob);
            ChunkSerializer.Read(ref inner, _world, pos, _ids);
            inner.ExpectEnd();
            installed++;
        }

        r.ExpectEnd();
        return installed;
    }
}
