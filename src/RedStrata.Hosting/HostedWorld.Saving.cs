using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using RedStrata.Core.Mathematics;
using RedStrata.World;

namespace RedStrata.Hosting;

/// <summary>
/// Saving. The owner thread copies what changed, the storage thread encodes and commits it, and a later tick, or the call that
/// waits, takes note of the outcome. One commit is on its way at a time, so an older state never replaces a newer one.
/// </summary>
public sealed partial class HostedWorld
{
    /// <summary>Newest records of players that are not known to be on disk.</summary>
    private readonly Dictionary<ulong, byte[]> _stagedPlayers = new();
    private readonly Dictionary<ulong, string> _playerErrors = new();

    /// <summary>The commit that is on its way.</summary>
    private SaveJob? _job;
    private bool _jobHasRegions;

    /// <summary>What to save next, once nothing is on its way.</summary>
    private bool _saveRegions;
    private bool _savePlayers;
    private SaveMode _saveMode;

    /// <summary>
    /// Players are stored one by one: the last commit had several parts and failed, so that each is tried alone, or these are
    /// players whose last write failed. One file that cannot be written costs only its own part. The set has the players whose
    /// turn is over.
    /// </summary>
    private bool _separate;
    private readonly HashSet<ulong> _tried = new();

    /// <summary>The regions were in a commit that failed. The next one with them is the last try of this save.</summary>
    private bool _retrying;
    private bool _jobIsFull;
    private bool _capturing;
    private Exception? _saveError;
    private bool _saveErrorLogged;

    /// <summary>
    /// Raised on the owner thread right before regions are copied for a commit: by a save, and when changed regions leave
    /// memory. A host that stores players passes their records to <see cref="StagePlayerRecord"/> here, and nothing else. They go
    /// into the same commit, so players and world are of the same moment after a crash. Loading a region, a tick and another save
    /// throw here. An exception is logged; the regions are written all the same.
    /// </summary>
    public event Action? Capturing;

    /// <summary>Number of regions in the most recent save. Diagnostic only.</summary>
    public int LastSaveStagedRegionCount { get; private set; }

    /// <summary>
    /// True from <see cref="BeginSave"/> or <see cref="BeginSavePlayers"/> until a tick has taken note of the outcome. Then
    /// <see cref="UnsavedRegionCount"/>, <see cref="SaveProblem"/>, <see cref="SaveError"/> and <see cref="PlayerSaveError"/> tell it.
    /// </summary>
    public bool IsSaving => _job is not null || _saveRegions || _savePlayers;

    /// <summary>Why the commit of the last save of the world failed. Null after a success. Every later save tries again.</summary>
    public Exception? SaveError => _saveError;

    /// <summary>Player records that are only in memory: staged, on their way to the disk or failed.</summary>
    public int StagedPlayerCount => _stagedPlayers.Count;

    /// <summary>
    /// Keeps a player record in memory until the next save, which stores it in one commit with the world: a crash leaves the
    /// player and the world at the same moment. <see cref="ReadPlayerRecord"/> returns it from now on. A record that cannot be
    /// written stays staged. Call it in <see cref="Capturing"/>: a save may start later than <see cref="BeginSave"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The record is larger than 64 KiB.</exception>
    public void StagePlayerRecord(ulong pid, ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (data.Length > MaxPlayerRecordBytes) throw new ArgumentException("Player record exceeds 64 KiB.", nameof(data));
        _stagedPlayers[pid] = data.ToArray();
        _tried.Remove(pid);
    }

    /// <summary>True while the newest record of the player is only in memory.</summary>
    public bool IsPlayerRecordStaged(ulong pid) => _stagedPlayers.ContainsKey(pid);

    /// <summary>Why the staged record of a player could not be written. Null when it was not tried yet or is on disk.</summary>
    public string? PlayerSaveError(ulong pid) => _playerErrors.GetValueOrDefault(pid);

    /// <summary>How many player records could not be written and why. Null when none failed. Every later save tries them again.</summary>
    public string? PlayerSaveProblem
    {
        get
        {
            foreach (string error in _playerErrors.Values)
            {
                return (_playerErrors.Count == 1 ? "1 player record" : _playerErrors.Count + " player records") + " could not be written: " + error;
            }

            return null;
        }
    }

    /// <summary>Drops a staged record. The one on disk, if any, stays.</summary>
    public void ForgetStagedPlayerRecord(ulong pid)
    {
        _stagedPlayers.Remove(pid);
        _playerErrors.Remove(pid);
    }

    /// <summary>
    /// Why regions with changes are held back: how many cannot be read, cannot be encoded, or wait for such a region because
    /// an entity walked between them. Null when nothing is. All other regions are saved as usual.
    /// </summary>
    public string? SaveProblem
    {
        get
        {
            int unreadable = 0;
            int unencodable = 0;
            int waiting = 0;
            bool nowhere = false;
            foreach (RegionPos pos in _bridge.Unencodable)
            {
                if (!_bridge.Quarantined.Contains(pos)) unencodable++;
            }

            foreach (RegionPos pos in _saveFailed)
            {
                if (pos == EntityScan.Nowhere) nowhere = true;
                else if (_bridge.IsUnencodable(pos) || _bridge.Quarantined.Contains(pos)) continue;
                else if (_bridge.IsInMemory(pos)) waiting++;
                else unreadable++;
            }

            string text = "";
            if (unreadable > 0) Add(Regions(unreadable) + " cannot be read");
            if (unencodable > 0) Add(Regions(unencodable) + " cannot be encoded");
            if (nowhere) Add("the game cannot tell the region of an entity");
            if (waiting > 0) Add(Regions(waiting) + (text.Length > 0 ? " held back by that" : " could not be written"));
            return text.Length > 0 ? text : null;

            void Add(string part) => text += text.Length > 0 ? ", " + part : part;
            static string Regions(int count) => count == 1 ? "1 region" : count + " regions";
        }
    }

    /// <summary>
    /// Starts a save of the world and of the staged players and returns at once. This call copies what changed; encoding and
    /// writing happen on another thread while the world ticks on. The save has the state of this call; when another save is
    /// still on its way, that of the tick in which it ends; <see cref="Capturing"/> tells the moment. Only <see cref="Tick"/> or <see cref="TickPaused"/> completes it, see <see cref="IsSaving"/>.
    /// </summary>
    /// <param name="mode">Which regions are written.</param>
    public void BeginSave(SaveMode mode = SaveMode.Incremental)
    {
        RequireIdentity();
        WantSave(regions: true, mode);
        AdvanceSave();
    }

    /// <summary>Like <see cref="BeginSave"/>, but only for the staged player records. Costs no look at the regions.</summary>
    public void BeginSavePlayers()
    {
        RequireIdentity();
        if (_stagedPlayers.Count == 0) return;
        WantSave(regions: false, SaveMode.Incremental);
        AdvanceSave();
    }

    /// <summary>
    /// Writes the staged player records and waits for them. Failures are told by <see cref="PlayerSaveError"/>. Finishes a save
    /// that is on its way.
    /// </summary>
    public void SavePlayers()
    {
        RequireIdentity();
        WantSave(regions: false, SaveMode.Incremental);
        _tried.Clear(); // a caller that waits wants every record tried now
        while (IsSaving) StepSave(wait: true);
    }

    /// <summary>Writes changed regions to storage and waits for the commit. Equivalent to <see cref="SaveAll(SaveMode)"/> with <see cref="SaveMode.Incremental"/>.</summary>
    public void SaveAll() => SaveAll(SaveMode.Incremental);

    /// <summary>
    /// Writes loaded regions and the staged player records to storage and waits for the commit; use <see cref="BeginSave"/> while
    /// the game runs. Before staging, every region that a persistent entity
    /// maps to is loaded and merged, so an entity moved into a non-resident region is written to that region's stored
    /// section rather than lost. A region that cannot be read or encoded is held back, together with those that share an
    /// entity with it; the others are written and <see cref="SaveProblem"/> tells about it. A player record that cannot be written
    /// throws nothing either, see <see cref="PlayerSaveError"/>.
    /// <see cref="SaveMode.Incremental"/> stages only regions whose voxels or persistent entities differ from their file.
    /// <see cref="SaveMode.Full"/> stages every loaded region.
    /// </summary>
    public void SaveAll(SaveMode mode)
    {
        RequireIdentity();
        WantSave(regions: true, mode);
        _tried.Clear();
        while (IsSaving) StepSave(wait: true);
        if (_saveError is { } error) ExceptionDispatchInfo.Throw(error);
    }

    private void WantSave(bool regions, SaveMode mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_capturing) throw new InvalidOperationException("A save is already starting.");
        _savePlayers = true;
        if (!regions) return;
        _saveMode = _saveRegions && _saveMode == SaveMode.Full ? SaveMode.Full : mode;
        _saveRegions = true;
    }

    /// <summary>Goes on with a save without waiting. An error does not leave the tick: it is logged once and every later save tries again.</summary>
    private void AdvanceSave()
    {
        try
        {
            while (IsSaving && StepSave(wait: false))
            {
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _saveError = ex;
        }

        if (IsSaving) return; // the outcome is still open
        if (_saveError is null)
        {
            _saveErrorLogged = false;
        }
        else if (!_saveErrorLogged)
        {
            _saveErrorLogged = true;
            _options.Logger?.Error("The world could not be saved. The changes stay in memory and every save tries them again.", _saveError);
        }
    }

    /// <summary>Completes the commit that is on its way, then starts the next one that is wanted. False when it would have to wait.</summary>
    private bool StepSave(bool wait)
    {
        try
        {
            if (_job is { } job)
            {
                if (!wait && !job.Commit.IsCompleted) return false;
                CompleteSave(job);
            }

            if (_saveRegions || _savePlayers)
            {
                if (_bridge.IsWriting)
                {
                    if (!wait) return false;
                    _bridge.FinishWriteback();
                }

                StartSave();
            }

            return true;
        }
        finally
        {
            _bridge.HostSaves = IsSaving;
        }
    }

    private void StartSave()
    {
        var job = new SaveJob();
        if (_separate && _savePlayers)
        {
            foreach (ulong pid in _stagedPlayers.Keys)
            {
                if (_tried.Add(pid) && StagePlayer(job, pid)) break;
            }

            if (job.Players.Count == 0)
            {
                _separate = false; // all had their turn
                _savePlayers = false;
                return;
            }
        }
        else
        {
            bool regions = _saveRegions;
            bool alone = false;
            if (regions)
            {
                RaiseCapturing();
                _savePlayers = true;
            }

            if (_savePlayers)
            {
                _tried.Clear();
                foreach (ulong pid in _stagedPlayers.Keys)
                {
                    if (_playerErrors.ContainsKey(pid)) alone |= !_retrying; // would probably fail the others too
                    else if (_tried.Add(pid)) StagePlayer(job, pid);
                }
            }

            _saveRegions = false;
            _savePlayers = alone;
            _separate = alone;
            _jobHasRegions = regions;
            _jobIsFull = regions && _saveMode == SaveMode.Full;
            if (regions)
            {
                _saveError = null;
                _bridge.HostSaves = true; // the loads below must not start a writeback
                _bridge.HostStages = true;
                try
                {
                    StageRegions(job, _saveMode == SaveMode.Full);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Code of the game failed. The players do not depend on it.
                    _saveError = ex;
                    _jobHasRegions = false;
                    _bridge.NotStored(job);
                    job.Regions.Clear();
                }
                finally
                {
                    _bridge.HostStages = false;
                }

                _jobHasRegions &= job.Regions.Count > 0;
                if (!_jobHasRegions) _retrying = false;
            }

            if (job.Players.Count == 0 && job.Regions.Count == 0) return;
        }

        job.Start(_persistence);
        _job = job;
        _bridge.HostJob = job;
    }

    private void RaiseCapturing()
    {
        if (Capturing is null) return;
        _capturing = true;
        try
        {
            Capturing.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _options.Logger?.Error("The players could not be prepared for a save. The world is saved without their newest state.", ex);
        }
        finally
        {
            _capturing = false;
        }
    }

    /// <summary>Regions that leave memory take the players along, or a crash would leave the players older than those regions.</summary>
    private void OnWritebackStarts(SaveJob job)
    {
        RaiseCapturing();
        foreach (ulong pid in _stagedPlayers.Keys)
        {
            if (!_playerErrors.ContainsKey(pid)) StagePlayer(job, pid);
        }
    }

    private void OnWritebackEnded(SaveJob job, Exception? error)
    {
        if (error is null) PlayersWritten(job);
        else if (job.Players.Count > 0) SaveOneByOne(); // finds out whether a player file was the reason
    }

    private void SaveOneByOne()
    {
        _separate = true;
        _tried.Clear();
        _savePlayers = true;
    }

    private bool StagePlayer(SaveJob job, ulong pid)
    {
        try
        {
            // The usual case, for every player in every save: this session has read or written the record, so nothing is lost.
            bool known = _seenPlayers.Contains(pid) && !_unreadPlayers.Contains(pid) && !_refusedRecords.Contains(pid) && !_damagedPlayers.Contains(pid);
            if (!known) KeepUnseenRecord(pid);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _playerErrors[pid] = ex.Message;
            return false;
        }

        job.Players.Add((pid, PlayerRecordName(pid), _stagedPlayers[pid]));
        return true;
    }

    private void CompleteSave(SaveJob job)
    {
        _job = null;
        _bridge.HostJob = null;
        bool hadRegions = _jobHasRegions;
        _jobHasRegions = false;
        _bridge.MarkChangedRegions(); // edits since the copy
        try
        {
            job.Commit.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _bridge.NotStored(job);
            if (job.Players.Count + (hadRegions ? 1 : 0) > 1 && !(hadRegions && _retrying))
            {
                SaveOneByOne();
                if (!hadRegions) return;
                _retrying = true;
                if (_jobIsFull) _saveMode = SaveMode.Full;
                _saveRegions = true;
                return;
            }

            if (!hadRegions)
            {
                foreach ((ulong pid, _, _) in job.Players)
                {
                    if (_stagedPlayers.ContainsKey(pid)) _playerErrors[pid] = ex.Message; // else it was written or dropped meanwhile
                }

                return;
            }

            _retrying = false;
            _saveError = ex;
            foreach (SaveJob.Region region in job.Regions) _saveFailed.Add(region.Pos);
            if (job.Players.Count > 0) SaveOneByOne(); // their files are not the reason
            return;
        }

        if (hadRegions) _retrying = false;
        _bridge.Stored(job);
        foreach (SaveJob.Region region in job.Regions)
        {
            if (!job.WasWritten(in region)) _saveFailed.Add(region.Pos);
            else if (!_bridge.IsChanged(region.Pos)) _voxelDirty.Remove(region.Pos);
        }

        if (job.Failures.Count > 0) LogSaveProblem();
        PlayersWritten(job);
    }

    private void PlayersWritten(SaveJob job)
    {
        foreach ((ulong pid, _, byte[] data) in job.Players)
        {
            _playerErrors.Remove(pid);
            if (_stagedPlayers.TryGetValue(pid, out byte[]? newest) && ReferenceEquals(newest, data)) _stagedPlayers.Remove(pid);
            OnPlayerWritten(pid);
        }
    }

    private void LogSaveProblem()
    {
        string? problem = _saveFailed.Count > 0 ? SaveProblem : null;
        if (problem is not null && problem != _loggedProblem)
        {
            _options.Logger?.Warn("The save is not complete: " + problem + ".");
        }

        _loggedProblem = problem;
    }

    /// <summary>Loads what the save needs and copies the regions to write into the job.</summary>
    private void StageRegions(SaveJob job, bool full)
    {
        _bridge.RetryNow(); // a save is worth a read now, however long the region has been failing
        _saveFailed.Clear();
        LastSaveStagedRegionCount = 0;

        // Load-merge before staging: a region with journaled edits is loaded (saved chunks installed, edits replayed)
        // so the saved file is never overwritten by an in-memory chunk that lacks its stored content.
        _scratch.Clear();
        foreach (RegionPos pos in _pending.Keys)
        {
            _scratch.Add(pos);
        }

        for (int i = 0; i < _scratch.Count; i++)
        {
            TryLoadForSave(_scratch[i]);
        }

        // A chunk of a region that was never loaded would replace everything stored there, so its region is loaded before
        // staging. A region that is leaving memory comes back the same way.
        _chunks.Clear();
        Voxels.CopyChunkPositions(_chunks);
        HashSet<RegionPos> inMemory = new();
        foreach (ChunkPos chunk in _chunks)
        {
            inMemory.Add(WorldLayout.RegionOfChunk(chunk));
        }

        _bridge.CollectStoredRegions(inMemory);
        foreach (RegionPos pos in inMemory)
        {
            if (!IsLoaded(pos))
            {
                TryLoadForSave(pos);
            }
        }

        // Load-merge entity targets: a persistent entity whose region moved into a non-resident region must be merged
        // with that region's stored entities before any source section is rewritten, or the moved entity is lost.
        // Each load can bring entities with other targets, and a damaged target sends its entities elsewhere, so this
        // repeats until nothing is missing. It is the last step that loads.
        HashSet<RegionPos> entityTargets = new();
        HashSet<RegionPos> unavailable = new() { EntityScan.Nowhere };
        bool complete = false;
        for (int pass = 0; !complete && pass < MaxTargetPasses; pass++)
        {
            complete = true;
            entityTargets.Clear();
            _bridge.ReadEntities().CopyRegions(entityTargets);
            foreach (RegionPos target in entityTargets)
            {
                if (IsLoaded(target) || unavailable.Contains(target))
                {
                    continue;
                }

                complete = false;
                if (!TryLoadForSave(target)) unavailable.Add(target);
            }
        }

        // Regions that a load above brought in on the side may have edits waiting.
        ReplayPending();

        // The journal holds every change, also a column that is stored in another way but shows the same cells, which raises no
        // event. Sealed after the loads above, so that replayed edits, which this save writes, do not come back as new changes.
        _bridge.MarkChangedRegions();

        _chunks.Clear();
        Voxels.CopyChunkPositions(_chunks);
        EntityScan entities = _bridge.ReadEntities();
        HashSet<RegionPos> candidates = new(_pending.Keys);
        foreach (ChunkPos chunk in _chunks)
        {
            candidates.Add(WorldLayout.RegionOfChunk(chunk));
        }

        candidates.UnionWith(entities.TiedRegions);
        entities.CopyRegions(candidates);
        _bridge.CollectStoredRegions(candidates); // the last entity may have left

        // Quarantined (corrupt) regions are never overwritten; the operator recovers them by hand.
        candidates.ExceptWith(_bridge.Quarantined);

        // Only a region whose stored data is in memory may be written: anything else would replace that data with the few
        // chunks, or no chunks, that happen to be here. The loads above may have started to load or unload more regions. Their
        // data is in memory as well. A region with journaled edits was not loaded either; they stay until it is.
        HashSet<RegionPos> blockedGroups = new();
        foreach (RegionPos region in candidates)
        {
            if (_pending.ContainsKey(region) || !_bridge.IsInMemory(region))
            {
                _saveFailed.Add(region);
                blockedGroups.Add(entities.GroupOf(region));
            }
        }

        List<(RegionPos Pos, byte[]? Section, EntityMark Mark, byte[]? GameData)> staged = new();
        foreach (RegionPos region in candidates)
        {
            if (_saveFailed.Contains(region))
            {
                continue;
            }

            if (blockedGroups.Contains(entities.GroupOf(region)))
            {
                _saveFailed.Add(region);
                continue;
            }

            try
            {
                byte[]? section = _bridge.EntitySectionOf(entities, region);
                EntityMark mark = EntityMark.Of(section);
                if (full || entities.IsTied(region) || !_bridge.IsStored(region, mark))
                {
                    staged.Add((region, section, mark, _bridge.GameDataOf(region)));
                }

                _bridge.Encoded(region);
            }
            catch (Exception ex)
            {
                _bridge.CannotEncode(region, ex);
                _saveFailed.Add(region);
                blockedGroups.Add(entities.GroupOf(region));
            }
        }

        foreach ((RegionPos region, byte[]? section, EntityMark mark, byte[]? gameData) in staged)
        {
            if (blockedGroups.Contains(entities.GroupOf(region))) _saveFailed.Add(region); // a later region of its group failed
            else _bridge.Capture(job, entities, region, section, mark, gameData);
        }

        LogSaveProblem();
        LastSaveStagedRegionCount = job.Regions.Count;
    }

    /// <summary>
    /// Loads a region that a save needs. An error, which is one of a handler of the game, costs only this region: it is held
    /// back and the others are saved.
    /// </summary>
    private bool TryLoadForSave(RegionPos pos)
    {
        try
        {
            return EnsureRegionLoaded(pos);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _options.Logger?.Error("Region " + pos + " could not be loaded for the save.", ex);
            return false;
        }
    }
}
