using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;

namespace RedStrata.View;

/// <content>Which columns the view holds, and whether they can be built.</content>
public sealed partial class WorldView
{
    /// <summary>Columns that one update may add around the viewer.</summary>
    private const int MaxNewColumns = 128;

    /// <summary>Lists what is too far away after the viewer moved to another chunk.</summary>
    private void FindLeaving()
    {
        int margin = _options.UnloadMargin;
        _leaving.Clear();
        foreach (KeyValuePair<long, ViewColumn> entry in _columns)
        {
            if (RingOf(entry.Value.Cx, entry.Value.Cz) > _radius + margin)
            {
                _leaving.Add(entry.Value);
            }
        }

        int kept = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            SectionPos section = _pending[i];
            if (RingOf(section.Cx, section.Cz) <= _radius + margin)
            {
                _pending[kept++] = section;
            }
            else if (_columns.TryGetValue(MathX.Pack(section.Cx, section.Cz), out ViewColumn? column))
            {
                // The viewer may be back before the column is dropped.
                column.Sections[section.Sy - _minSection].Queued = false;
                column.Unlisted = true;
            }
        }

        _pending.RemoveRange(kept, _pending.Count - kept);
    }

    /// <summary>Drops the listed columns for a limited time. All of them can be thousands after a jump.</summary>
    private void Leave()
    {
        if (_leaving.Count == 0)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();
        double limit = Limit(LeaveMs);
        do
        {
            ViewColumn column = _leaving[^1];
            _leaving.RemoveAt(_leaving.Count - 1);
            HideSections(column);
            _columns.Remove(MathX.Pack(column.Cx, column.Cz));
            _freeColumns.Push(column);
        }
        while (_leaving.Count > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds < limit);
    }

    /// <summary>Adds the missing columns of the radius, nearest first.</summary>
    private void HoldColumns()
    {
        int last = _columns.Count + MaxNewColumns;
        foreach (ColumnOrder.Offset o in _order)
        {
            if (o.Ring > _radius)
            {
                continue;
            }

            if (_columns.Count >= last)
            {
                return;
            }

            Hold(_centerX + o.Dx, _centerZ + o.Dz);
        }
    }

    private void Hold(int cx, int cz)
    {
        ref ViewColumn? slot = ref _columns.GetValueRefOrAddDefault(MathX.Pack(cx, cz), out bool existed)!;
        if (existed)
        {
            return;
        }

        if (!_freeColumns.TryPop(out slot))
        {
            slot = new ViewColumn(_sectionCount);
        }

        (slot.Cx, slot.Cz) = (cx, cz);
        (slot.ReadyUpdate, slot.BuildableUpdate, slot.Stale, slot.Unlisted, slot.Resident) = (0, 0, _sectionCount, true, 0);
        for (int i = 0; i < _sectionCount; i++)
        {
            slot.Sections[i] = new SectionState { Version = ++_versions };
        }
    }

    /// <summary>The cells and the light of the column can be read.</summary>
    private bool IsReady(ViewColumn column)
    {
        if (column.ReadyUpdate != _update)
        {
            column.ReadyUpdate = _update;
            column.Ready = _streamer.IsReady(column.Cx, column.Cz);
        }

        return column.Ready;
    }

    /// <summary>The column and its 8 neighbours are ready and lit.</summary>
    private bool IsBuildable(ViewColumn column)
    {
        if (column.BuildableUpdate == _update)
        {
            return column.Buildable;
        }

        column.BuildableUpdate = _update;
        column.Buildable = false;
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int cx = column.Cx + dx, cz = column.Cz + dz;
                if (!(_columns.TryGetValue(MathX.Pack(cx, cz), out ViewColumn? neighbour) ? IsReady(neighbour) : _streamer.IsReady(cx, cz)))
                {
                    return false;
                }
            }
        }

        column.Buildable = true;
        return true;
    }
}
