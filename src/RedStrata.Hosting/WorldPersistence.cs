using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>Result of loading one region from storage.</summary>
public enum RegionLoadOutcome
{
    /// <summary>No payload is stored for the region.</summary>
    NotPresent,
    /// <summary>Chunks (and entities, when requested) were installed into the world.</summary>
    Loaded,
    /// <summary>The stored payload was malformed or could not be installed; the region is rolled back and nothing escapes as an exception.</summary>
    Failed,
    /// <summary>The stored payload is intact on disk but could not be read (transient IO error); nothing was changed and the load may be retried.</summary>
    IoError,
}

/// <summary>Outcome of <see cref="WorldPersistence.LoadRegion(RegionPos)"/> and its entity-aware overload.</summary>
/// <param name="Outcome">Load result. <see cref="RegionLoadOutcome.Failed"/> means the region was rolled back.</param>
/// <param name="Chunks">Number of chunks installed.</param>
/// <param name="EntityPayload">Raw entity section bytes when no entity world was supplied; otherwise null.</param>
/// <param name="Bytes">Stored payload size in bytes (0 when nothing was read).</param>
/// <param name="HasEntitySection">True when the stored region contains an entity section.</param>
/// <param name="Error">Why the payload could not be installed, when an exception told it.</param>
public readonly record struct RegionLoad(RegionLoadOutcome Outcome, int Chunks, byte[]? EntityPayload,
    int Bytes = 0, bool HasEntitySection = false, Exception? Error = null)
{
    /// <summary>Mark of the entity section in the file, for <see cref="ResidencyStorageBridge"/>.</summary>
    internal EntityMark Entities { get; init; } = EntityMark.None;

    /// <summary>The file has data of the game, or, after a failure, some of it was handed out.</summary>
    internal bool HasGameData { get; init; }
}

/// <summary>
/// Saves dirty voxel regions into Storage region payloads and loads them back.
/// A region payload is a section container with a "chunks" section (id 1) and an optional
/// caller-supplied entity section (id 2), the fluid levels (id 3) when the host simulates fluids, and the
/// data of the game (id 4). Sections of older versions are upgraded in memory when they are read and written in the current
/// version when the region is saved for another reason.
/// </summary>
public sealed partial class WorldPersistence
{
    /// <summary>Section id of the chunk list.</summary>
    public const ushort ChunksSectionId = 1;
    /// <summary>Section id reserved for entity payloads.</summary>
    public const ushort EntitiesSectionId = 2;
    /// <summary>Section id of the fluid levels.</summary>
    public const ushort FluidsSectionId = 3;
    /// <summary>Section id of the data of the game, see <see cref="IRegionData"/>.</summary>
    public const ushort GameDataSectionId = 4;
    /// <summary>Version of the chunk section layout.</summary>
    public const ushort ChunksSectionVersion = 2;

    private const ushort EntitiesSectionVersion = 1;
    private const int MaxChunksPerRegion = 4096;
    private const int MaxChunkBlobBytes = 16 * 1024 * 1024;

    private readonly WorldDirectory _directory;
    private readonly VoxelWorld _world;
    private readonly IdTranslation? _ids;
    private readonly MigrationRegistry _migrations = new();
    private readonly List<ChunkPos> _scratch = new();
    private byte[]? _record;

    /// <summary>Stored fluid levels of loaded regions that <see cref="TakeFluids"/> has not handed out yet.</summary>
    private readonly Dictionary<RegionPos, (byte[] Section, List<StoredFluid> Cells)> _storedFluids = new();

    /// <summary>Creates persistence for one world and its storage directory.</summary>
    /// <param name="directory">Open storage directory.</param>
    /// <param name="world">World that is saved and filled.</param>
    /// <param name="ids">Stored numbers of materials and block states. Null stores the ids themselves.</param>
    /// <param name="oldMinY">Lowest Y of the world when chunks of version 1 were written. Null: that of the world.</param>
    public WorldPersistence(WorldDirectory directory, VoxelWorld world, IdTranslation? ids = null, int? oldMinY = null)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _ids = ids;
        int lowestSection = (oldMinY ?? world.Layout.MinY) / WorldLayout.SectionHeight;
        _migrations.Register(ChunksSectionId, 1, section => UpgradeChunks(section, lowestSection));
    }

    /// <summary>Data that the game keeps with each region.</summary>
    internal RegionDataSet GameData { get; init; } = new([]);

    /// <summary>The rule whose levels are saved. Null keeps the stored levels of a region as they are.</summary>
    internal IFluidRule? Fluids { get; set; }

    /// <summary>
    /// The stored levels of a loaded region, empty when there are none. From now on <see cref="Fluids"/> answers for the region, so
    /// call it once and hand them over.
    /// </summary>
    internal IReadOnlyList<StoredFluid> TakeFluids(RegionPos region) =>
        _storedFluids.Remove(region, out (byte[] Section, List<StoredFluid> Cells) stored) ? stored.Cells : [];

    /// <summary>Forgets what is kept here for a region that leaves memory.</summary>
    internal void Forget(RegionPos region)
    {
        GameData.Forget(region);
        _storedFluids.Remove(region);
        Fluids?.RegionUnloaded(region);
    }

    /// <summary>
    /// World record that is not on disk yet. It goes with every commit until one succeeds, because the regions in that commit
    /// may use what is new in it.
    /// </summary>
    internal byte[]? Record
    {
        get => Volatile.Read(ref _record);
        set => Volatile.Write(ref _record, value);
    }

    /// <summary>Stages every dirty region of a change set into a snapshot, retiring regions left empty.</summary>
    /// <param name="snapshot">Snapshot to receive region payloads.</param>
    /// <param name="changes">Sealed change set from <see cref="VoxelWorld.Seal"/>.</param>
    /// <param name="entitySectionOf">Optional source of entity section bytes per region.</param>
    public void Stage(WorldSnapshot snapshot, ChangeSet changes, Func<RegionPos, byte[]?>? entitySectionOf = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(changes);
        foreach (RegionPos region in changes.DirtyRegions)
        {
            StageRegion(snapshot, region, entitySectionOf?.Invoke(region));
        }
    }

    /// <summary>
    /// Stages one region's current in-memory state. Regions with no chunks and no entity section are retired.
    /// </summary>
    /// <param name="snapshot">Snapshot to receive the region payload.</param>
    /// <param name="region">Region to stage.</param>
    /// <param name="entities">Entity section bytes for the region, or null when it has no persistent entities.</param>
    public void StageRegion(WorldSnapshot snapshot, RegionPos region, byte[]? entities)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        RegionCapture capture = Capture(region, entities, GameData.Write(region));
        Stage(snapshot, capture, Encode(capture));
    }

    /// <summary>Stages what <see cref="Encode"/> returned.</summary>
    internal static void Stage(WorldSnapshot snapshot, RegionCapture region, byte[]? payload)
    {
        if (payload is null)
        {
            snapshot.RetireRegion(region.Pos);
            return;
        }

        snapshot.SetRegion(region.Pos, payload);
        if (region.Format > WorldDirectory.BaseFormat) snapshot.RequireFormat(region.Format);
    }

    /// <summary>Copies what <see cref="Encode"/> needs. On the thread that owns the world; a small part of the work.</summary>
    internal RegionCapture Capture(RegionPos region, byte[]? entities, byte[]? gameData)
    {
        var chunks = new List<ChunkSnapshot>();
        _scratch.Clear();
        _world.CopyChunkPositions(region, _scratch);
        foreach (ChunkPos pos in _scratch)
        {
            if (_world.CaptureChunk(pos) is { } chunk) chunks.Add(chunk);
        }

        bool stored = _storedFluids.TryGetValue(region, out var fluids);
        return new RegionCapture(region, chunks, entities, stored ? fluids.Section : null,
            stored || Fluids is null ? null : FluidSerializer.Capture(region, Fluids, _world), gameData);
    }

    /// <summary>
    /// The file content for a copy of a region, on any thread and only once for each copy, or null when there is nothing to
    /// store. Throws when it cannot be written, so that a region that fails is known before anything is staged.
    /// </summary>
    internal byte[]? Encode(RegionCapture region)
    {
        byte[]? chunks = BuildChunkSection(region.Chunks);
        byte[]? entities = region.Entities;
        byte[]? fluids = region.Fluids is null ? region.StoredFluids : FluidSerializer.Encode(region.Fluids, _world.Layout.MinY, _ids);
        if (chunks is null && entities is null && fluids is null && region.GameData is null)
        {
            return null;
        }

        var writer = new SectionWriter();
        if (chunks is not null)
        {
            writer.Add(ChunksSectionId, ChunksSectionVersion, chunks);
        }

        if (entities is not null)
        {
            writer.Add(EntitiesSectionId, EntitiesSectionVersion, entities);
        }

        if (fluids is not null)
        {
            writer.Add(FluidsSectionId, FluidSerializer.FormatVersion, fluids);
        }

        if (region.GameData is not null)
        {
            writer.Add(GameDataSectionId, RegionDataSet.SectionVersion, region.GameData);
        }

        byte[] payload = writer.Build();
        if (payload.Length > WorldSnapshot.MaxRegionBytes)
        {
            throw new InvalidOperationException("The region takes " + payload.Length + " bytes; the limit is " + WorldSnapshot.MaxRegionBytes + ".");
        }

        return payload;
    }

    /// <summary>Commits a staged snapshot atomically. The returned task yields the new revision.</summary>
    public Task<long> Commit(WorldSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        byte[]? record = Record;
        if (record is not null) snapshot.SetGlobal(WorldRecord.FileName, record);
        return Finish(_directory.Commit(snapshot), record);
    }

    /// <summary>Like <see cref="Commit(WorldSnapshot)"/>, but the storage thread calls <paramref name="build"/> for the snapshot.</summary>
    internal Task<long> Commit(Func<WorldSnapshot> build)
    {
        byte[]? record = Record;
        Task<long> commit = _directory.Commit(() =>
        {
            WorldSnapshot snapshot = build();
            if (record is not null) snapshot.SetGlobal(WorldRecord.FileName, record);
            return snapshot;
        });
        return Finish(commit, record);
    }

    private async Task<long> Finish(Task<long> commit, byte[]? record)
    {
        long revision = await commit.ConfigureAwait(false);
        Interlocked.CompareExchange(ref _record, null, record);
        return revision;
    }

    private byte[]? BuildChunkSection(List<ChunkSnapshot> chunks)
    {
        var blobs = new List<(ChunkPos Pos, byte[] Bytes)>(chunks.Count);
        using var chunkWriter = new ByteWriter();
        foreach (ChunkSnapshot chunk in chunks)
        {
            if (ChunkSerializer.IsEmpty(chunk)) continue;
            chunkWriter.Reset();
            ChunkSerializer.Write(chunk, chunkWriter, _ids);
            blobs.Add((chunk.Pos, chunkWriter.ToArray()));
        }

        if (blobs.Count == 0)
        {
            return null;
        }

        using var w = new ByteWriter();
        w.WriteVarU32((uint)blobs.Count);
        foreach ((ChunkPos pos, byte[] bytes) in blobs)
        {
            w.WriteI32(pos.X);
            w.WriteI32(pos.Z);
            w.WriteBlob(bytes);
        }

        return w.ToArray();
    }

}
