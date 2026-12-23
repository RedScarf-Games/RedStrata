using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View;

/// <content>Building meshes: the list of pending sections, the jobs and the uploads.</content>
public sealed partial class WorldView
{
    private const int MaxStartsPerPass = 32;
    private const int MaxFailures = 3;

    /// <summary>
    /// Sections per worker that wait, are built or wait for their upload. Workers get new ones only once per frame. If these are
    /// too few to keep them busy that long, as with slow frames, the view allows more, up to <see cref="MaxJobs"/> in all.
    /// </summary>
    private const int JobsPerWorker = 4;
    private const int MaxJobs = 64;

    /// <summary>
    /// A section that changes all the time, such as one with flowing water, would never show anything new if only current results
    /// counted. After this many outdated ones in a row the next is shown.
    /// </summary>
    private const int MaxOutdated = 2;

    /// <summary>Sections up to this distance in cells go before other work of the scheduler.</summary>
    private const double NearDistance = 32;

    private readonly BuildJob?[] _jobs;
    private readonly List<SectionPos> _pending = new();
    private readonly Candidate[] _nearest;
    private readonly int _minSlots;
    private int _slots;
    private int _inFlight;
    private int _nextUpload;
    private int _nextListed;
    private readonly MeshBuffer _nothing = new();

    /// <summary>
    /// Lists the sections that need a mesh and whose surroundings are there. Those without anything to draw, usually most of
    /// them, are done at once. It takes at most the time for reading cells, and goes on in the next update.
    /// </summary>
    private void Enqueue(long start, double limit)
    {
        _touched = false;
        long now = _time.GetTimestamp();
        bool any = false;

        // Nearest first, but every second update goes on where the time ran out, so that changes nearby cannot hold up the rest.
        bool resume = (_update & 1) != 0;
        int first = resume && _nextListed < _order.Length ? _nextListed : 0;
        for (int n = 0; n < _order.Length; n++)
        {
            int index = (first + n) % _order.Length;
            ColumnOrder.Offset o = _order[index];
            if (o.Ring > _radius + _options.UnloadMargin
                || !_columns.TryGetValue(MathX.Pack(_centerX + o.Dx, _centerZ + o.Dz), out ViewColumn? column)
                || !column.Unlisted)
            {
                continue;
            }

            // Beyond the radius only what is shown already is kept up to date, or removed if that is not possible any more.
            bool inside = o.Ring <= _radius;
            if (!inside && column.Resident == 0)
            {
                continue;
            }

            if (!IsBuildable(column))
            {
                if (!inside)
                {
                    HideSections(column);
                }

                continue;
            }

            if (any && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= limit)
            {
                _touched = true;
                _nextListed = resume ? index : _nextListed;
                return;
            }

            bool unlisted = false;
            for (int i = 0; i < _sectionCount; i++)
            {
                ref SectionState section = ref column.Sections[i];
                if (section.Shown == section.Version || section.Queued || section.Building != 0 || section.Failures >= MaxFailures)
                {
                    continue; // whatever ends one of these states marks the column again
                }

                if (!inside && section.Shown == 0)
                {
                    unlisted = true;
                    continue;
                }

                if (section.Failures > 0 && now < section.RetryAt)
                {
                    unlisted = true;
                    _touched = true;
                    continue;
                }

                any = true; // columns whose sections all wait for something else do not count
                var at = new SectionPos(column.Cx, i + _minSection, column.Cz);
                if (section.EditedAt == 0 && _builder.IsEmpty(at))
                {
                    Show(column, ref section, at, section.Version, _nothing);
                    continue;
                }

                section.Queued = true;
                _pending.Add(at);
            }

            column.Unlisted = unlisted;
        }
    }

    /// <summary>
    /// Takes finished jobs. Outdated results are dropped, except after <see cref="MaxOutdated"/> others, and their sections are
    /// listed again in the next update.
    /// </summary>
    private void Upload()
    {
        if (_inFlight == 0)
        {
            return;
        }

        AdjustSlots();
        long start = Stopwatch.GetTimestamp();
        double limit = Limit(_options.UploadMs);
        ShowGroups(start, limit);
        bool uploaded = false;
        int first = _nextUpload; // where the time ran out, so that every slot has its turn
        for (int n = 0; n < _jobs.Length; n++)
        {
            int slot = (first + n) % _jobs.Length;
            BuildJob? job = _jobs[slot];
            if (job?.Handle is not { IsCompleted: true } handle || job.Grouped)
            {
                continue;
            }

            SectionPos at = job.Section;
            if (!_columns.TryGetValue(MathX.Pack(at.Cx, at.Cz), out ViewColumn? column)
                || column.Sections[at.Sy - _minSection].Building != job.Version)
            {
                Free(job); // the view has left this place
                continue;
            }

            ref SectionState section = ref column.Sections[at.Sy - _minSection];
            if (handle.Error is { } error)
            {
                Fail(ref section, at, job.Version, error);
            }
            else if (section.Version == job.Version || (section.Outdated >= MaxOutdated && MayShowOutdated(column, in section)))
            {
                if (uploaded && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= limit)
                {
                    _nextUpload = slot;
                    return;
                }

                _touched |= section.Version != job.Version;
                Show(column, ref section, at, job.Version, job.Build.Mesh);
                uploaded = true;
            }
            else
            {
                _touched = true;
                section.Outdated = (byte)Math.Min(section.Outdated + 1, MaxOutdated);
            }

            section.Building = 0;
            column.Unlisted |= section.Shown != section.Version;
            Free(job);
        }
    }

    /// <summary>Allows more jobs if the workers have finished all of them since the last update, and fewer if most still wait.</summary>
    private void AdjustSlots()
    {
        int unfinished = 0;
        foreach (BuildJob? job in _jobs)
        {
            unfinished += job?.Handle is { IsCompleted: false } ? 1 : 0;
        }

        if (unfinished == 0 && _inFlight >= _slots && _pending.Count > 0)
        {
            _slots = Math.Min(_slots * 2, MaxJobs);
        }
        else if (unfinished > _slots / 2 && _slots > _minSlots)
        {
            _slots--;
        }
    }

    /// <summary>Not for a section that was taken off the screen, or whose surroundings are gone.</summary>
    private bool MayShowOutdated(ViewColumn column, in SectionState section) =>
        section.Shown != 0 || (RingOf(column.Cx, column.Cz) <= _radius && IsBuildable(column));

    /// <summary>Puts a mesh on the screen. The section stays stale if it is not that of the current version.</summary>
    private void Show(ViewColumn column, ref SectionState section, SectionPos at, long version, MeshBuffer mesh)
    {
        _sink.Set(at, mesh);
        if (section.Shown == 0)
        {
            _resident++;
            if (++column.Resident == _sectionCount)
            {
                _coverVersion++;
            }
        }

        section.Shown = version;
        section.Outdated = 0;
        if (version == section.Version)
        {
            section.Failures = 0;
            column.Stale--;
        }
    }

    /// <summary>Reads the nearest pending sections and hands them to workers, as far as time and free jobs allow.</summary>
    private void StartBuilds(long start, double limit)
    {
        bool started = false;
        Span<int> taken = stackalloc int[MaxStartsPerPass];
        bool first = true;
        while (_pending.Count > 0 && _inFlight < _slots)
        {
            // Many sections in a row may turn out to need no job.
            if (!first && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= limit)
            {
                return;
            }

            first = false;
            int found = FindNearest(Math.Min(_slots - _inFlight, _nearest.Length));
            int count = 0;
            while (count < found && _inFlight < _slots && (!started || Stopwatch.GetElapsedTime(start).TotalMilliseconds < limit))
            {
                Candidate next = _nearest[count];
                taken[count++] = next.Index;
                started |= StartBuild(_pending[next.Index], next.DistanceSquared);
            }

            // From the back, so that the indices of the others stay valid.
            taken[..count].Sort();
            for (int i = count - 1; i >= 0; i--)
            {
                _pending[taken[i]] = _pending[^1];
                _pending.RemoveAt(_pending.Count - 1);
            }

            if (count < found)
            {
                return;
            }
        }
    }

    /// <summary>Fills <see cref="_nearest"/> in order of distance and returns how many it has.</summary>
    private int FindNearest(int max)
    {
        int found = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            SectionPos s = _pending[i];
            const double Half = WorldLayout.ChunkSize / 2.0;
            double dx = (s.Cx * (double)WorldLayout.ChunkSize) + Half - _focus.X;
            double dy = (s.Sy * (double)WorldLayout.SectionHeight) + Half - _focus.Y;
            double dz = (s.Cz * (double)WorldLayout.ChunkSize) + Half - _focus.Z;
            double distance = (dx * dx) + (dy * dy) + (dz * dz);
            if (found == max && distance >= _nearest[found - 1].DistanceSquared)
            {
                continue;
            }

            int at = found < max ? found++ : found - 1;
            for (; at > 0 && _nearest[at - 1].DistanceSquared > distance; at--)
            {
                _nearest[at] = _nearest[at - 1];
            }

            _nearest[at] = new Candidate(i, distance);
        }

        return found;
    }

    /// <summary>False if the section was not read, because it needs no mesh any more or its surroundings are gone.</summary>
    private bool StartBuild(SectionPos at, double distanceSquared)
    {
        if (!_columns.TryGetValue(MathX.Pack(at.Cx, at.Cz), out ViewColumn? column))
        {
            return false;
        }

        ref SectionState section = ref column.Sections[at.Sy - _minSection];
        section.Queued = false;
        column.Unlisted = true;
        if (section.Shown == section.Version || section.Building != 0
            || (section.Shown == 0 && RingOf(at.Cx, at.Cz) > _radius)
            || !IsBuildable(column))
        {
            return false;
        }

        JobPriority priority = distanceSquared <= NearDistance * NearDistance ? JobPriority.High : JobPriority.Normal;
        if (section.EditedAt != 0)
        {
            return StartGroup(at, priority);
        }

        TryGather(ref section, at, priority, grouped: false);
        return true;
    }

    /// <summary>Reads a section and hands it to a worker. Null if the looks of the game threw, which must not stop the other sections.</summary>
    private BuildJob? TryGather(ref SectionState section, SectionPos at, JobPriority priority, bool grouped)
    {
        BuildJob job = FreeJob();
        try
        {
            job.Build.Gather(at);
        }
        catch (Exception e)
        {
            job.Build.Release();
            Fail(ref section, at, section.Version, e);
            return null;
        }

        job.Start(_scheduler, at, section.Version, priority, grouped);
        section.Building = section.Version;
        _inFlight++;
        return job;
    }

    private void Fail(ref SectionState section, SectionPos at, long version, Exception error)
    {
        _touched = true;
        if (section.Version != version)
        {
            _log.Error($"Building section {at.Cx}, {at.Sy}, {at.Cz} failed; it has changed since and is built again.", error);
            return;
        }

        section.Failures++;
        section.RetryAt = _time.GetTimestamp() + _time.TimestampFrequency;
        _log.Error(
            $"Building section {at.Cx}, {at.Sy}, {at.Cz} failed ({section.Failures} of {MaxFailures}); "
            + (section.Failures < MaxFailures ? "it is tried again in a second." : "it waits for the next edit."), error);
    }

    private BuildJob FreeJob()
    {
        for (int i = 0; i < _jobs.Length; i++)
        {
            BuildJob job = _jobs[i] ??= new BuildJob(_builder.CreateBuild(), i);
            if (job.Handle is null)
            {
                return job;
            }
        }

        throw new InvalidOperationException("No free job."); // callers check the count
    }

    private void Free(BuildJob job)
    {
        job.Free();
        _inFlight--;
        if (job.Slot >= MaxJobs)
        {
            _jobs[job.Slot] = null; // only a very large group needs so many
        }
    }

    private void HideSections(ViewColumn column)
    {
        for (int i = 0; i < _sectionCount; i++)
        {
            ref SectionState section = ref column.Sections[i];
            if (section.Shown != 0)
            {
                _sink.Remove(new SectionPos(column.Cx, i + _minSection, column.Cz));
                _resident--;
            }

            // A running job for the old version finds a newer one and drops its result.
            section = new SectionState { Version = ++_versions, Building = section.Building };
        }

        (column.Stale, column.Unlisted, column.Resident) = (_sectionCount, true, 0);
        _coverVersion++;
    }

    private readonly record struct Candidate(int Index, double DistanceSquared);
}
