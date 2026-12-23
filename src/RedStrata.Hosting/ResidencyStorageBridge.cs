using System;
using System.Collections.Generic;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Storage;
using RedStrata.World;
using RedStrata.World.Regions;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting;

/// <summary>
/// Executes <see cref="RegionResidency"/> plans against storage. Loads are synchronous in v1.
/// Regions with changes or entities that leave residency stay in memory on a writeback list until a commit succeeds;
/// an IO failure leaves them there, so a later <see cref="Apply"/> retries. The commit runs on the storage thread and a later
/// Apply releases the memory of those regions that did not change since they were copied for it.
/// </summary>
/// <remarks>
/// Read failures are split by cause. A transient IO error (<see cref="RegionLoadOutcome.IoError"/>)
/// is retried on later Apply calls with exponential backoff. A corrupt region is quarantined: it
/// stays base-only in memory, its file is never overwritten (writeback is refused and SaveAll skips
/// it), and a diagnostic is logged. Operator recovery: stop the host and put back an intact copy of the
/// file from a backup. Removing the file does not help: the manifest lists it, so a missing file is damage too.
/// </remarks>
public sealed class ResidencyStorageBridge
{
    private const int MaxBackoffShift = 6;

    /// <summary>
    /// Copying a region for its commit takes time from the tick. So one commit has one region, plus those that
    /// must share it, and one more for each this many that wait. The others stay in memory until their turn.
    /// </summary>
    internal const int BacklogPerExtraWrite = 32;

    /// <summary>
    /// Applies to wait when no region of the writeback list can be written, because the pass over all entities is not free: about
    /// 4 ms for 100,000. A load or a new region on the list ends the wait. Only an entity that walks back does not.
    /// </summary>
    private const int BlockedPause = 1 << MaxBackoffShift;

    private readonly WorldPersistence _persistence;
    private readonly RegionResidency _residency;
    private readonly VoxelWorld _world;
    private readonly WorldDirectory _directory;
    private readonly EntityWorld? _entities;
    private readonly ComponentCodecRegistry? _codecs;
    private readonly Func<EntityWorld, Entity, RegionPos>? _gameRegionOf;

    /// <summary>The region an entity is stored in: <see cref="StoreRegionOf"/>, or null without entity persistence.</summary>
    private readonly Func<EntityWorld, Entity, RegionPos>? _regionOf;

    /// <summary>Regions on their way out of memory, in the order they will be written.</summary>
    private readonly List<RegionPos> _writeback = new();
    private readonly HashSet<RegionPos> _inWriteback = new();
    private readonly List<string> _diagnostics = new();

    /// <summary>Regions whose stored data was read and is still in memory, whatever residency thinks of them.</summary>
    private readonly HashSet<RegionPos> _inMemory = new();

    /// <summary>Regions in memory with voxel changes that are neither in their file nor in a commit on its way.</summary>
    private readonly HashSet<RegionPos> _changed = new();

    /// <summary>Entity section in the file of each region in memory, as far as it is known.</summary>
    private readonly Dictionary<RegionPos, EntityMark> _fileMarks = new();

    /// <summary>The commit of regions that leave memory, while it is on its way.</summary>
    private SaveJob? _job;

    /// <summary>Entity sections of regions in memory when the host has no codecs at all. They are written back as they are.</summary>
    private readonly Dictionary<RegionPos, byte[]> _unreadEntities = new();

    /// <summary>Regions in memory that have or had an entity section in their file.</summary>
    private readonly HashSet<RegionPos> _entitySections = new();

    /// <summary>Regions in memory that have or had data of the game.</summary>
    private readonly HashSet<RegionPos> _withGameData = new();

    /// <summary>The region whose stored data is being read, and whether the game marked it as changed meanwhile.</summary>
    private RegionPos? _loading;
    private bool _changedWhileLoading;

    /// <summary>The region whose file holds each live persistent entity. Entities that were never written are absent.</summary>
    private readonly Dictionary<ulong, RegionPos> _storedIn = new();

    /// <summary>The entities in the file of each region in memory: the other way round of <see cref="_storedIn"/>.</summary>
    private readonly Dictionary<RegionPos, List<ulong>> _storedIds = new();
    private readonly EntityScan _scan = new();
    private bool _scanCurrent;

    /// <summary>The game could not place an entity in the current pass, and whether that is in the log.</summary>
    private bool _placeFailed;
    private bool _placeFailureLogged;

    /// <summary>Regions that cannot be encoded, with the Apply that tries them again.</summary>
    private readonly Dictionary<RegionPos, long> _unencodable = new();

    /// <summary>Regions not in memory that a waiting region depends on.</summary>
    private readonly List<RegionPos> _awaited = new();
    private readonly HashSet<RegionPos> _blocked = new();
    private readonly HashSet<RegionPos> _wanted = new();
    private readonly List<ulong> _restored = new();
    private readonly HashSet<RegionPos> _quarantined = new();
    private readonly Dictionary<RegionPos, RetryState> _retry = new();
    private readonly ByteWriter _entityWriter = new(1024);
    private readonly Logger? _logger;
    private long _applyCount;
    private ulong _sealedStamp;
    private int _writeFailures;
    private long _writeNotBefore;
    private long _scanNotBefore;

    /// <summary>Retry bookkeeping for a region whose last load hit a transient IO error.</summary>
    private readonly record struct RetryState(int Attempts, long NotBefore);

    /// <summary>Creates a bridge. Entity parts are skipped when <paramref name="entities"/> is null.</summary>
    public ResidencyStorageBridge(WorldPersistence persistence, RegionResidency residency, VoxelWorld world,
        WorldDirectory directory, EntityWorld? entities = null, ComponentCodecRegistry? codecs = null,
        Func<EntityWorld, Entity, RegionPos>? regionOf = null, Logger? logger = null)
    {
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _residency = residency ?? throw new ArgumentNullException(nameof(residency));
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _entities = entities;
        _codecs = codecs;
        _gameRegionOf = regionOf;
        _regionOf = regionOf is null ? null : StoreRegionOf;
        _logger = logger;
        Unknown = entities is null ? null : new UnknownComponents(entities);
        if (entities is not null && (codecs is null || regionOf is null))
        {
            throw new ArgumentException("Entity persistence needs both a codec registry and a regionOf delegate.");
        }
    }

    /// <summary>Data of components without a codec. Null without entity persistence.</summary>
    internal UnknownComponents? Unknown { get; }

    /// <summary>Regions whose stored data is in memory.</summary>
    internal int LoadedCount => _inMemory.Count;

    /// <summary>Called for each region with changes in the voxel journal, once per seal, and for one marked while it was read.</summary>
    internal Action<RegionPos>? RegionChanged { get; init; }

    /// <summary>Called for each region whose writeback was committed.</summary>
    internal Action<RegionPos>? RegionWritten { get; init; }

    /// <summary>Called when the stored data of a region is in memory, also when there was none.</summary>
    internal Action<RegionPos>? RegionArrived { get; init; }

    /// <summary>Called after the chunks and entities of a region left memory, and when a load failed after the game got a part.</summary>
    internal Action<RegionPos>? RegionReleased { get; init; }

    /// <summary>Waits for each writeback instead of letting it run beside the ticks, so that a test gives the same steps each time.</summary>
    internal bool BlockOnWrites { get; init; }

    /// <summary>
    /// The host has a commit of its own on its way or wants one. No writeback starts meanwhile, because the older of two copies
    /// of a region must never be written last. Regions with nothing to write leave memory all the same.
    /// </summary>
    internal bool HostSaves { get; set; }

    /// <summary>The host is choosing the regions of a save, so none may leave memory.</summary>
    internal bool HostStages { get; set; }

    /// <summary>The save of the host that is on its way.</summary>
    internal SaveJob? HostJob { get; set; }

    /// <summary>Regions are about to be copied for a writeback. The host adds the players of the same moment.</summary>
    internal Action<SaveJob>? WritebackStarts { get; init; }

    /// <summary>A writeback has ended, with the error of a failed one. The host takes note of the players in it.</summary>
    internal Action<SaveJob, Exception?>? WritebackEnded { get; init; }

    /// <summary>A writeback is on its way.</summary>
    internal bool IsWriting => _job is not null;

    /// <summary>Regions detached dirty and not yet submitted.</summary>
    public int PendingWriteback => _writeback.Count;

    /// <summary>Diagnostics produced by the most recent entity loads (cleared on each Apply).</summary>
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    /// <summary>Regions whose stored data was corrupt. They are base-only and never written back.</summary>
    public IReadOnlySet<RegionPos> Quarantined => _quarantined;

    /// <summary>Runs one residency tick and executes its plan, then flushes pending writebacks.</summary>
    /// <param name="now">Monotonic time in nanoseconds for residency.</param>
    /// <param name="viewers">Viewer positions used for residency decisions.</param>
    public void Apply(long now, ReadOnlySpan<RegionResidency.Viewer> viewers)
    {
        _applyCount++;
        _scanCurrent = false;
        _diagnostics.Clear();
        MarkChangedRegions();
        RegionResidency.Plan plan = _residency.Tick(now, viewers, _directory.CommittedRevision);

        // plan.Releases needs no work: FlushWriteback released the memory when it committed.
        foreach (RegionPos pos in plan.Revives)
        {
            // Data never left memory; the region is dirty again.
            Dequeue(pos);
        }

        foreach (RegionResidency.DetachRequest d in plan.Detaches)
        {
            Leave(d.Pos, d.Dirty);
        }

        // A load is installed at once but attached by a later tick. Cancelled between the two, it is in memory.
        foreach (RegionPos pos in plan.Cancels)
        {
            if (_inMemory.Contains(pos))
            {
                Leave(pos, dirty: false);
            }
        }

        foreach (RegionPos pos in plan.Retries)
        {
            Enqueue(pos);
        }

        foreach (RegionResidency.LoadRequest load in plan.Loads)
        {
            RunLoad(load);
        }

        FlushWriteback(now);
    }

    /// <summary>
    /// Takes a region out of memory, through the writeback list when it may differ from its file. Nothing reports a
    /// changed component, so a region with entities always takes that way.
    /// </summary>
    private void Leave(RegionPos pos, bool dirty)
    {
        if (!dirty && !HostStages && !Holds(_job, pos) && !Holds(HostJob, pos) && !_changed.Contains(pos) && !HasEntities(pos))
        {
            ReleaseMemory(pos);
        }
        else
        {
            Enqueue(pos);
        }
    }

    private static bool Holds(SaveJob? job, RegionPos pos)
    {
        if (job is null) return false;
        foreach (SaveJob.Region region in job.Regions)
        {
            if (region.Pos == pos) return true;
        }

        return false;
    }

    private void Enqueue(RegionPos pos)
    {
        if (!_inWriteback.Add(pos)) return;
        _writeback.Add(pos);
        _scanNotBefore = 0;
    }

    private bool Dequeue(RegionPos pos) => _inWriteback.Remove(pos) && _writeback.Remove(pos);

    /// <summary>
    /// Seals the voxel change journal and marks every changed resident region dirty, so edits in any
    /// region (not only the focus) reach storage when the region is released.
    /// </summary>
    internal void MarkChangedRegions()
    {
        // Every journaled change takes a new stamp. Sealing an empty journal would allocate on each tick.
        if (_world.CurrentStamp == _sealedStamp)
        {
            return;
        }

        _sealedStamp = _world.CurrentStamp;
        ChangeSet changes = _world.Seal();
        if (changes.IsEmpty)
        {
            return;
        }

        foreach (RegionPos pos in changes.DirtyRegions)
        {
            if (!_quarantined.Contains(pos))
            {
                _residency.MarkDirty(pos);
                if (_inMemory.Contains(pos)) _changed.Add(pos);
                RegionChanged?.Invoke(pos);
            }
        }
    }

    /// <summary>A region in memory differs from its file, although the change journal may not say so.</summary>
    internal void MarkChanged(RegionPos pos)
    {
        _changed.Add(pos);
        _residency.MarkDirty(pos);
    }

    /// <summary>The data of the game in a region in memory has changed.</summary>
    internal void MarkGameDataChanged(RegionPos pos)
    {
        _withGameData.Add(pos);
        MarkChanged(pos);
    }

    /// <summary>
    /// A mark for the region that is being read: the game converted data of an older version. It counts once the region is in
    /// memory. False for every other region.
    /// </summary>
    internal bool MarkedWhileLoading(RegionPos pos)
    {
        if (_loading != pos) return false;
        _changedWhileLoading = true;
        return true;
    }

    /// <summary>Forgets the backoff after storage errors, so that the next Apply reads and writes again at once.</summary>
    internal void RetryNow()
    {
        _retry.Clear();
        _writeNotBefore = 0;
        _scanNotBefore = 0;
        foreach (RegionPos pos in _unencodable.Keys)
        {
            _unencodable[pos] = 0;
        }
    }

    private void RunLoad(RegionResidency.LoadRequest load)
    {
        if (_quarantined.Contains(load.Pos))
        {
            _residency.Failed(load.Pos, load.Ticket);
            return;
        }

        // Waiting for its writeback, so memory is newer than the file. It stays on the writeback list.
        if (_inMemory.Contains(load.Pos))
        {
            _residency.Arrived(load.Pos, load.Ticket, 0);
            return;
        }

        // Still inside the backoff window after an earlier IO error: re-list for a later tick.
        if (_retry.TryGetValue(load.Pos, out RetryState wait) && _applyCount < wait.NotBefore)
        {
            _residency.Refused(load.Pos, load.Ticket);
            return;
        }

        RegionLoad result;
        _restored.Clear();
        _loading = load.Pos;
        _changedWhileLoading = false;
        try
        {
            result = _entities is null || _codecs is null || _regionOf is null
                ? _persistence.LoadRegion(load.Pos)
                : _persistence.LoadRegion(load.Pos, _entities, _codecs, _diagnostics, _restored, Unknown);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Errors in the data are an outcome, so this one is about reading the file: the next loads go on, and this one is retried.
            result = new RegionLoad(RegionLoadOutcome.IoError, 0, null, Error: ex);
        }
        finally
        {
            _loading = null;
        }

        if (result.Outcome == RegionLoadOutcome.IoError)
        {
            int attempts = (_retry.TryGetValue(load.Pos, out RetryState prev) ? prev.Attempts : 0) + 1;
            int shift = Math.Min(attempts, MaxBackoffShift);
            _retry[load.Pos] = new RetryState(attempts, _applyCount + (1L << shift));
            _diagnostics.Add($"Region {load.Pos} read failed with IO error (attempt {attempts}); retrying later.");
            _residency.Refused(load.Pos, load.Ticket);
            return;
        }

        _retry.Remove(load.Pos);

        if (result.Outcome == RegionLoadOutcome.Failed)
        {
            // Corrupt stored data: quarantine so the file is never overwritten.
            _quarantined.Add(load.Pos);
            _diagnostics.Add($"Region {load.Pos} is corrupt and quarantined (base-only, not written back). "
                + "Restore its region file from a backup and restart to recover.");
            _logger?.Warn("Region " + load.Pos + " is damaged. It shows freshly generated terrain and is never written; "
                + "its file stays on disk.", result.Error);
            _residency.Failed(load.Pos, load.Ticket);
            _scanCurrent = false; // entities in this region are stored elsewhere from now on
            _scanNotBefore = 0;
            if (result.HasGameData) RegionReleased?.Invoke(load.Pos);
            return;
        }

        if (result.HasGameData) _withGameData.Add(load.Pos);
        if (result.EntityPayload is not null)
        {
            _unreadEntities[load.Pos] = result.EntityPayload;
        }
        else if (result.HasEntitySection)
        {
            _entitySections.Add(load.Pos);
        }

        foreach (ulong id in _restored)
        {
            _storedIn[id] = load.Pos;
        }

        if (_restored.Count > 0) _storedIds[load.Pos] = new List<ulong>(_restored);
        _scanCurrent = false;
        _scanNotBefore = 0;
        _inMemory.Add(load.Pos);
        _fileMarks[load.Pos] = result.Entities;
        _residency.Arrived(load.Pos, load.Ticket, result.Bytes);
        if (_changedWhileLoading)
        {
            MarkGameDataChanged(load.Pos);
            RegionChanged?.Invoke(load.Pos);
        }

        RegionArrived?.Invoke(load.Pos);
    }

    private void FlushWriteback(long now)
    {
        if (_job is not null && _job.Commit.IsCompleted) FinishWriteback();

        // Never overwrite a quarantined (corrupt) region file.
        if (_writeback.Count > 0 && _quarantined.Count > 0)
        {
            _writeback.RemoveAll(_quarantined.Contains);
            _inWriteback.ExceptWith(_quarantined);
        }

        if (_writeback.Count == 0)
        {
            _awaited.Clear();
            return;
        }

        // In every Apply: a region that others wait for must come, and stay until they are written.
        foreach (RegionPos pos in _awaited)
        {
            _residency.Pin(pos, now);
        }

        if (HostSaves || _job is not null) return;

        // The pass over the entities is not free, so it waits until something can be written.
        if (_applyCount < _writeNotBefore || _applyCount < _scanNotBefore)
        {
            return;
        }

        EntityScan scan = CurrentEntities();
        FindBlockedGroups(scan, now);
        HashSet<RegionPos> batch = ChooseBatch(scan);
        if (batch.Count == 0)
        {
            _scanNotBefore = _applyCount + BlockedPause;
            return;
        }

        StartWriteback(scan, batch);
        if (BlockOnWrites && _job is not null) FinishWriteback();
    }

    /// <summary>Waits for the writeback that is on its way, if any, and releases what it wrote.</summary>
    internal void FinishWriteback()
    {
        if (_job is not { } job) return;
        _job = null;
        MarkChangedRegions();
        long revision;
        try
        {
            revision = job.Commit.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            NotStored(job);
            PostponeWrites(job, ex);
            WritebackEnded?.Invoke(job, ex);
            return;
        }

        _writeFailures = 0;
        Stored(job);
        WritebackEnded?.Invoke(job, null);
        EntityScan scan = ReadEntities();
        List<RegionPos> unchanged = new();
        foreach (SaveJob.Region region in job.Regions)
        {
            if (!job.WasWritten(in region) || _changed.Contains(region.Pos)) continue;
            RegionWritten?.Invoke(region.Pos);

            // Nothing reports a changed component, so the entities are compared.
            if (_inWriteback.Contains(region.Pos) && HoldsEntities(scan, region.Pos, region.Mark)) unchanged.Add(region.Pos);
        }

        foreach (RegionPos pos in unchanged) Release(pos, revision, scan);
    }

    private void Release(RegionPos pos, long revision, EntityScan scan)
    {
        if (Dequeue(pos) && (_residency.Submitted(pos, revision) || _residency.State(pos) == RegionResidency.RegionState.Absent))
        {
            ReleaseMemory(pos, scan);
        }
    }

    private bool HoldsEntities(EntityScan scan, RegionPos pos, EntityMark mark)
    {
        try
        {
            return EntityMark.Of(EntitySectionOf(scan, pos)) == mark;
        }
        catch (Exception)
        {
            return false; // the next writeback reports it
        }
    }

    /// <summary>True when the file of a region in memory holds what is here. <paramref name="entities"/>: its entity section now.</summary>
    internal bool IsStored(RegionPos pos, EntityMark entities) =>
        !_changed.Contains(pos) && _fileMarks.TryGetValue(pos, out EntityMark stored) && stored == entities;

    /// <summary>Copies a region for a commit. Every job must end in <see cref="Stored"/> or <see cref="NotStored"/>.</summary>
    internal void Capture(SaveJob job, EntityScan scan, RegionPos pos, byte[]? section, EntityMark mark, byte[]? gameData)
    {
        Span<(ulong Id, Entity Entity)> members = _unreadEntities.ContainsKey(pos) ? default : scan.MembersOf(pos);
        var ids = new ulong[members.Length];
        for (int i = 0; i < ids.Length; i++) ids[i] = members[i].Id;
        job.Regions.Add(new SaveJob.Region(_persistence.Capture(pos, section, gameData), scan.GroupOf(pos), mark, ids, _changed.Remove(pos)));
    }

    /// <summary>A commit succeeded. Regions that it could not encode stay as they were.</summary>
    internal void Stored(SaveJob job)
    {
        _scanCurrent = false;
        _scanNotBefore = 0;
        foreach ((RegionPos pos, Exception error) in job.Failures) CannotEncode(pos, error);
        foreach (SaveJob.Region region in job.Regions)
        {
            if (job.WasWritten(in region)) ForgetStored(region.Pos);
        }

        foreach (SaveJob.Region region in job.Regions)
        {
            if (!job.WasWritten(in region))
            {
                if (region.Changed) _changed.Add(region.Pos);
                continue;
            }

            _fileMarks[region.Pos] = region.Mark;
            if (region.Entities.Length == 0) continue;
            foreach (ulong id in region.Entities) _storedIn[id] = region.Pos;
            _storedIds[region.Pos] = new List<ulong>(region.Entities);
        }

        if (job.Failures.Count > 0) MoveToEnd(pos => job.Regions.Exists(r => r.Pos == pos && !job.WasWritten(in r)));
    }

    /// <summary>A commit failed: nothing of it is in a file.</summary>
    internal void NotStored(SaveJob job)
    {
        foreach (SaveJob.Region region in job.Regions)
        {
            if (region.Changed) _changed.Add(region.Pos);
        }
    }

    /// <summary>True when the voxels of a region changed since the last copy that was made for a commit.</summary>
    internal bool IsChanged(RegionPos pos) => _changed.Contains(pos);

    /// <summary>
    /// Finds the groups that cannot be written now, because one of their regions is not in memory or was not encodable a
    /// moment ago. A missing region that a waiting one depends on is requested.
    /// </summary>
    private void FindBlockedGroups(EntityScan scan, long now)
    {
        _blocked.Clear();
        _awaited.Clear();
        _wanted.Clear();
        foreach (RegionPos pos in _writeback)
        {
            _wanted.Add(scan.GroupOf(pos));
        }

        foreach (RegionPos pos in scan.TiedRegions)
        {
            if (_inMemory.Contains(pos)) continue;
            RegionPos group = scan.GroupOf(pos);
            _blocked.Add(group);
            if (pos != EntityScan.Nowhere && _wanted.Contains(group))
            {
                _awaited.Add(pos);
                _residency.Pin(pos, now);
            }
        }

        foreach ((RegionPos pos, long notBefore) in _unencodable)
        {
            if (_applyCount < notBefore) _blocked.Add(scan.GroupOf(pos));
        }
    }

    /// <summary>The next regions of the writeback list that can be written, each with its group.</summary>
    private HashSet<RegionPos> ChooseBatch(EntityScan scan)
    {
        int ready = 0;
        foreach (RegionPos pos in _writeback)
        {
            if (!_blocked.Contains(scan.GroupOf(pos))) ready++;
        }

        // After a failure one at a time: the file that cannot be written must not hold back the others.
        int limit = _writeFailures > 0 ? 1 : 1 + (ready / BacklogPerExtraWrite);
        var batch = new HashSet<RegionPos>();
        for (int i = 0; i < _writeback.Count && limit > 0; i++)
        {
            RegionPos pos = _writeback[i];
            if (_blocked.Contains(scan.GroupOf(pos))) continue;
            limit--;
            if (!batch.Contains(pos)) scan.CopyGroup(pos, batch);
        }

        return batch;
    }

    /// <summary>
    /// Copies the batch and hands it to the storage thread. The group of a region whose entities cannot be encoded leaves it and
    /// goes to the end of the list. A region that its file holds already leaves memory at once.
    /// </summary>
    private void StartWriteback(EntityScan scan, HashSet<RegionPos> batch)
    {
        var sections = new List<(RegionPos Pos, byte[]? Section, EntityMark Mark, byte[]? GameData)>(batch.Count);
        List<RegionPos> stored = new();
        HashSet<RegionPos>? failed = null;
        foreach (RegionPos pos in batch)
        {
            if (failed is not null && failed.Contains(scan.GroupOf(pos))) continue;
            try
            {
                byte[]? section = EntitySectionOf(scan, pos);
                EntityMark mark = EntityMark.Of(section);
                if (!scan.IsTied(pos) && IsStored(pos, mark)) stored.Add(pos);
                else sections.Add((pos, section, mark, GameDataOf(pos)));
                _unencodable.Remove(pos);
            }
            catch (Exception ex)
            {
                CannotEncode(pos, ex);
                (failed ??= new HashSet<RegionPos>()).Add(scan.GroupOf(pos));
            }
        }

        if (failed is not null)
        {
            MoveToEnd(pos => failed.Contains(scan.GroupOf(pos)));
            sections.RemoveAll(s => failed.Contains(scan.GroupOf(s.Pos)));
        }

        if (sections.Count > 0)
        {
            var job = new SaveJob();
            WritebackStarts?.Invoke(job);
            foreach ((RegionPos pos, byte[]? section, EntityMark mark, byte[]? gameData) in sections) Capture(job, scan, pos, section, mark, gameData);
            job.Start(_persistence);
            _job = job;
        }

        foreach (RegionPos pos in stored)
        {
            RegionWritten?.Invoke(pos);
            Release(pos, _directory.CommittedRevision, scan);
        }
    }

    /// <summary>Regions that the last attempt could not turn into bytes. They stay in memory and are tried again later.</summary>
    internal Dictionary<RegionPos, long>.KeyCollection Unencodable => _unencodable.Keys;

    internal bool IsUnencodable(RegionPos pos) => _unencodable.ContainsKey(pos);

    /// <summary>The region was encoded, so an earlier failure no longer holds.</summary>
    internal void Encoded(RegionPos pos) => _unencodable.Remove(pos);

    /// <summary>Remembers a region whose content, mostly a component of the game, cannot be encoded. Logged once until it can.</summary>
    internal void CannotEncode(RegionPos pos, Exception error)
    {
        if (!_unencodable.ContainsKey(pos))
        {
            _logger?.Error("Region " + pos + " cannot be encoded, so it is not saved. It stays in memory and its file keeps the old "
                + "state. The other regions are saved.", error);
        }

        _unencodable[pos] = _applyCount + (1L << MaxBackoffShift);
    }

    /// <summary>
    /// After a failed commit its regions stay in memory and go to the end of the list, so that the others get their turn. The
    /// pauses grow, so that a broken disk does not cost a write in every tick.
    /// </summary>
    private void PostponeWrites(SaveJob batch, Exception error)
    {
        if (_writeFailures++ == 0)
        {
            _logger?.Warn("Regions that left the play area cannot be written; they stay in memory until a write succeeds.", error);
        }

        _writeNotBefore = _applyCount + (1L << Math.Min(_writeFailures, MaxBackoffShift));
        MoveToEnd(pos => batch.Regions.Exists(r => r.Pos == pos));
    }

    private void MoveToEnd(Predicate<RegionPos> which)
    {
        List<RegionPos> moved = _writeback.FindAll(which);
        _writeback.RemoveAll(which);
        _writeback.AddRange(moved);
    }

    /// <summary>Reads all entities again. The result is valid until entities change or the next call.</summary>
    internal EntityScan ReadEntities()
    {
        if (_entities is not null && _regionOf is not null)
        {
            _placeFailed = false;
            _scan.Read(_entities, _regionOf, _storedIn);
            if (!_placeFailed) _placeFailureLogged = false;
        }

        _scanCurrent = true;
        return _scan;
    }

    /// <summary>The entities as they are in this Apply, read at most once between two loads.</summary>
    private EntityScan CurrentEntities() => _scanCurrent ? _scan : ReadEntities();

    /// <summary>Forgets which entities the file of a region holds.</summary>
    private void ForgetStored(RegionPos pos)
    {
        if (!_storedIds.Remove(pos, out List<ulong>? ids)) return;
        foreach (ulong id in ids)
        {
            if (_storedIn.TryGetValue(id, out RegionPos stored) && stored == pos) _storedIn.Remove(id);
        }
    }

    /// <summary>
    /// The region whose file holds the entity: the game's answer, or the nearest undamaged region when that one is
    /// quarantined. A damaged file is never written, so an entity that walks into its region would otherwise be lost.
    /// <see cref="EntityScan.Nowhere"/> when the game's answer is an exception.
    /// </summary>
    private RegionPos StoreRegionOf(EntityWorld world, Entity entity)
    {
        RegionPos home;
        try
        {
            home = _gameRegionOf!(world, entity);
        }
        catch (Exception ex)
        {
            // The component with the position may be one that the game no longer has.
            if (Unknown!.Of(entity).Length > 0 && _storedIn.TryGetValue(world.Get<PersistentId>(entity).Value, out RegionPos stored)) return stored;
            _placeFailed = true;
            if (!_placeFailureLogged)
            {
                _placeFailureLogged = true;
                _logger?.Error("The game cannot tell the region of a persistent entity, so the entity is not saved. The region that "
                    + "stores it is not written either.", ex);
            }

            return EntityScan.Nowhere;
        }

        if (_quarantined.Count == 0 || !_quarantined.Contains(home))
        {
            return home;
        }

        // Ends: the number of damaged regions is finite. The fixed order gives the same answer in every session.
        for (int ring = 1; ; ring++)
        {
            for (int dx = -ring; dx <= ring; dx++)
            {
                for (int dz = -ring; dz <= ring; dz++)
                {
                    var near = new RegionPos(home.X + dx, home.Z + dz);
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) == ring && !_quarantined.Contains(near))
                    {
                        return near;
                    }
                }
            }
        }
    }

    private bool HasEntities(RegionPos pos) =>
        _entities is not null && _regionOf is not null && !_quarantined.Contains(pos)
        && (_entitySections.Contains(pos) || CurrentEntities().MembersOf(pos).Length > 0);

    /// <summary>
    /// Adds every region in memory that a save must look at although it may hold neither chunks nor entities: its file had
    /// an entity section or data of the game, it waits for its writeback, or it could not be encoded before.
    /// </summary>
    internal void CollectStoredRegions(HashSet<RegionPos> into)
    {
        into.UnionWith(_entitySections);
        into.UnionWith(_withGameData);
        into.UnionWith(_writeback);
        into.UnionWith(_unencodable.Keys);
    }

    /// <summary>True while the region's stored data is in memory. A region in writeback is, until its commit.</summary>
    internal bool IsInMemory(RegionPos pos) => _inMemory.Contains(pos);

    /// <summary>
    /// Returns the entity section to write for <paramref name="pos"/>, or null when the region has no persistent
    /// entities. The whole region file is replaced, so null also removes a stored section.
    /// </summary>
    internal byte[]? EntitySectionOf(EntityScan scan, RegionPos pos)
    {
        if (_unreadEntities.TryGetValue(pos, out byte[]? unread)) return unread;
        Span<(ulong Id, Entity Entity)> members = scan.MembersOf(pos);
        if (_entities is null || _codecs is null || members.Length == 0)
        {
            return null;
        }

        _entityWriter.Reset();
        EntityPersistence.WriteMembers(_entities, _codecs, members, _entityWriter, Unknown);
        _entitySections.Add(pos);
        return _entityWriter.ToArray();
    }

    /// <summary>The section with the data of the game for a region that is about to be copied. Null when there is none.</summary>
    internal byte[]? GameDataOf(RegionPos pos)
    {
        byte[]? section = _persistence.GameData.Write(pos);
        if (section is not null) _withGameData.Add(pos);
        return section;
    }

    /// <summary>Unloads a region. Without <paramref name="scan"/> it has no entities.</summary>
    private void ReleaseMemory(RegionPos pos, EntityScan? scan = null)
    {
        Dequeue(pos);
        _unencodable.Remove(pos); // what could not be encoded is gone, or the region would have stayed
        _entitySections.Remove(pos);
        _withGameData.Remove(pos);
        _unreadEntities.Remove(pos);
        _changed.Remove(pos);
        _fileMarks.Remove(pos);
        _inMemory.Remove(pos);
        _world.UnloadRegion(pos);
        _persistence.Forget(pos);
        ForgetStored(pos);
        if (scan is not null)
        {
            foreach ((_, Entity entity) in scan.MembersOf(pos))
            {
                _entities!.Destroy(entity);
            }

            _scanCurrent = false;
        }

        RegionReleased?.Invoke(pos);
    }
}
