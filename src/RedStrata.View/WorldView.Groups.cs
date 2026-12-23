using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;

namespace RedStrata.View;

/// <content>
/// Edits. A face between two cells belongs to one of them, so an edit at the border of two sections takes a cell out of one mesh and puts
/// a face into the other. Sections that are connected by such edits form a group. It is read, built and shown as one.
/// An edit that comes later waits for its own group, and the result of the one before is still shown, because it fits together.
/// </content>
public sealed partial class WorldView
{
    /// <summary>
    /// Sections of a group, with something to draw or without. Larger groups are cut and shown in parts, and gaps between the parts can be seen until the
    /// last one is there. One frame has to upload a whole group, which would be too much without a limit.
    /// </summary>
    internal const int MaxGroup = 256;

    private readonly List<EditGroup> _groups = new(); // oldest first
    private readonly Stack<EditGroup> _freeGroups = new();
    private readonly List<SectionPos> _collected = new();

    /// <summary>Starts the group of a section. False if it has to wait, because one of its sections is being built or not ready.</summary>
    private bool StartGroup(SectionPos seed, JobPriority priority)
    {
        bool ready = Collect(seed);
        EditGroup? group = null;
        foreach (SectionPos at in _collected)
        {
            ViewColumn column = _columns[MathX.Pack(at.Cx, at.Cz)];
            ref SectionState section = ref column.Sections[at.Sy - _minSection];
            section.Collected = false;
            column.Unlisted = true;
            if (!ready)
            {
                continue;
            }

            (section.EditedAt, section.Links) = (0, 0);
            BuildJob? job = null;
            if (_builder.IsEmpty(at))
            {
                section.Building = section.Version;
            }
            else if ((job = TryGather(ref section, at, priority, grouped: true)) is null)
            {
                // The looks of the game threw. The others are shown without this one, so a gap can be seen between them until it is built again.
                // The same goes for one that fails on a worker, see Show. Holding the group back would hide the edit as long as the game throws.
                continue;
            }

            group ??= _freeGroups.TryPop(out EditGroup? free) ? free : new EditGroup();
            group.Members.Add((at, section.Version, job));
        }

        _collected.Clear();
        _touched = true;
        if (group is null)
        {
            return ready;
        }

        if (group.IsDone)
        {
            Show(group); // nothing to draw in all of it
        }
        else
        {
            _groups.Add(group);
        }

        return true;
    }

    /// <summary>Finds the edited sections that are connected to one of them. False if the group cannot be read now.</summary>
    private bool Collect(SectionPos seed)
    {
        // Where the surroundings are missing for longer, such as next to a column that cannot be loaded, the others go on without it.
        long patience = _time.GetTimestamp() - _time.TimestampFrequency;
        AddToGroup(_columns[MathX.Pack(seed.Cx, seed.Cz)], seed.Sy);
        for (int i = 0; i < _collected.Count; i++)
        {
            SectionPos at = _collected[i];
            for (uint links = _columns[MathX.Pack(at.Cx, at.Cz)].Sections[at.Sy - _minSection].Links; links != 0; links &= links - 1)
            {
                int n = BitOperations.TrailingZeroCount(links), index = at.Sy + (n / 9) - 1 - _minSection;
                if ((uint)index >= (uint)_sectionCount
                    || !_columns.TryGetValue(MathX.Pack(at.Cx + (n % 3) - 1, at.Cz + (n / 3 % 3) - 1), out ViewColumn? column))
                {
                    continue;
                }

                ref readonly SectionState section = ref column.Sections[index];
                bool inside = RingOf(column.Cx, column.Cz) <= _radius;
                if (section.EditedAt == 0 || section.Collected || (!inside && section.Shown == 0))
                {
                    continue;
                }

                if (section.Building != 0)
                {
                    return false;
                }

                if (!IsBuildable(column))
                {
                    if (inside && section.EditedAt > patience)
                    {
                        return false;
                    }

                    continue;
                }

                if (_collected.Count == MaxGroup)
                {
                    return true;
                }

                AddToGroup(column, index + _minSection);
            }
        }

        return true;

        void AddToGroup(ViewColumn column, int sy)
        {
            column.Sections[sy - _minSection].Collected = true;
            _collected.Add(new SectionPos(column.Cx, sy, column.Cz));
        }
    }

    /// <summary>Shows finished groups for a limited time, at least one. A group is never divided.</summary>
    private void ShowGroups(long start, double limit)
    {
        bool shown = false;
        int kept = 0;
        for (int i = 0; i < _groups.Count; i++)
        {
            EditGroup group = _groups[i];
            if (!group.IsDone || (shown && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= limit))
            {
                _groups[kept++] = group;
                continue;
            }

            Show(group);
            shown = true;
        }

        _groups.RemoveRange(kept, _groups.Count - kept);
    }

    private void Show(EditGroup group)
    {
        foreach ((SectionPos at, long version, BuildJob? job) in group.Members)
        {
            // Otherwise the view has left this place.
            if (_columns.TryGetValue(MathX.Pack(at.Cx, at.Cz), out ViewColumn? column)
                && column.Sections[at.Sy - _minSection].Building == version)
            {
                ref SectionState section = ref column.Sections[at.Sy - _minSection];
                if (job?.Handle!.Error is { } error)
                {
                    Fail(ref section, at, version, error);
                }
                else if (section.Version == version || MayShowOutdated(column, in section))
                {
                    Show(column, ref section, at, version, job?.Build.Mesh ?? _nothing);
                }

                section.Building = 0;
                column.Unlisted |= section.Shown != section.Version;
            }

            if (job is not null)
            {
                Free(job);
            }
        }

        _touched = true;
        group.Members.Clear();
        _freeGroups.Push(group);
    }
}
