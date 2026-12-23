using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Storage;
using RedStrata.World.Fluids;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>Content mark of a serialized entity section. <see cref="None"/> stands for a region with no section.</summary>
internal readonly record struct EntityMark(ulong Hash, int Length)
{
    public static readonly EntityMark None = new(0, -1);

    public static EntityMark Of(byte[]? section) =>
        section is null ? None : new EntityMark(XxHash64.Compute(section), section.Length);
}

/// <summary>A copy of one region that no longer changes with the world.</summary>
/// <param name="Pos">The region.</param>
/// <param name="Chunks">Its chunks.</param>
/// <param name="Entities">Its entity section. Encoded already, because components are read through code of the game.</param>
/// <param name="StoredFluids">The fluid section of the file, when nobody has taken it over yet.</param>
/// <param name="Fluids">Its fluid levels otherwise. Null without a simulator.</param>
/// <param name="GameData">Its section of <see cref="IRegionData"/>. Encoded already, by code of the game.</param>
internal sealed record RegionCapture(RegionPos Pos, List<ChunkSnapshot> Chunks, byte[]? Entities, byte[]? StoredFluids, List<StoredFluid>? Fluids,
    byte[]? GameData)
{
    /// <summary>The world format that can hold this.</summary>
    public ushort Format => GameData is not null || Chunks.Exists(static c => c.HasFills) ? (ushort)3 : WorldDirectory.BaseFormat;
}

/// <summary>
/// One commit on its way to the disk. The owner thread fills it, <see cref="Build"/> runs on the storage thread, and the owner
/// thread reads the outcome after <see cref="Commit"/> has completed.
/// </summary>
internal sealed class SaveJob
{
    private readonly HashSet<RegionPos> _failedGroups = new();

    /// <summary>A region in the commit.</summary>
    /// <param name="Content">What is written.</param>
    /// <param name="Group">Stands for the regions that must be written together with this one.</param>
    /// <param name="Mark">Mark of its entity section.</param>
    /// <param name="Entities">Ids of its entities.</param>
    /// <param name="Changed">Its voxels differed from the file when it was copied.</param>
    public readonly record struct Region(RegionCapture Content, RegionPos Group, EntityMark Mark, ulong[] Entities, bool Changed)
    {
        public RegionPos Pos => Content.Pos;
    }

    public List<Region> Regions { get; } = new();

    public List<(ulong Pid, string Name, byte[] Data)> Players { get; } = new();

    /// <summary>Regions that could not be encoded. They and their groups are not in the commit.</summary>
    public List<(RegionPos Pos, Exception Error)> Failures { get; } = new();

    public Task<long> Commit { get; private set; } = Task.FromResult(0L);

    public bool WasWritten(in Region region) => !_failedGroups.Contains(region.Group);

    public void Start(WorldPersistence persistence) => Commit = persistence.Commit(() => Build(persistence));

    private WorldSnapshot Build(WorldPersistence persistence)
    {
        var payloads = new byte[]?[Regions.Count];
        for (int i = 0; i < payloads.Length; i++)
        {
            Region region = Regions[i];
            if (!WasWritten(in region)) continue;
            try
            {
                payloads[i] = persistence.Encode(region.Content);
            }
            catch (Exception ex)
            {
                Failures.Add((region.Pos, ex));
                _failedGroups.Add(region.Group);
            }
        }

        var snapshot = new WorldSnapshot();
        for (int i = 0; i < payloads.Length; i++)
        {
            Region region = Regions[i];
            if (WasWritten(in region)) WorldPersistence.Stage(snapshot, region.Content, payloads[i]);
        }

        foreach ((_, string name, byte[] data) in Players) snapshot.SetGlobal(name, data);
        return snapshot;
    }
}
