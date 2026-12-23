using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <content>The light of the held columns.</content>
public sealed partial class ColumnStreamer
{
    /// <summary>Cells the light solver visits between two looks at the clock.</summary>
    internal const int LightSlice = 1024;

    /// <summary>
    /// Columns that may wait for their light at a time. The solver works in the order of the requests, so a long queue would
    /// keep a viewer who has moved waiting for places he has left.
    /// </summary>
    private const int MaxLightQueue = 32;

    private readonly List<Int3> _lightChanges = new();

    // Columns whose light was requested and is not solved yet, as of the last Stream.
    private readonly List<StreamColumn> _unlit = new();

    // Columns with edits whose light the solver may not have finished, and the work list of Relight.
    private readonly List<StreamColumn> _lightEdits = new();
    private readonly List<(int Cx, int Cz)> _relight = new();
    private bool _lightBusy;
    private bool _lightWaits;

    /// <summary>The light around the focuses; null until <see cref="EnableLight"/>. Read it, but leave the changes to the streamer.</summary>
    public VoxelLightField? Light { get; private set; }

    /// <summary>
    /// Turns light on, which can be done once. Without this call a view does it if its looks have a light delegate; a view that
    /// exists already would not show the light, so that is refused.
    /// </summary>
    /// <param name="light">
    /// Emission and opacity of a cell. Workers call it too, several at a time, and not for every cell. So it must always give
    /// the same answer for the same <see cref="CellInfo"/> and must not read game state that can change. A cell for which it
    /// throws counts as clear.
    /// </param>
    /// <exception cref="InvalidOperationException">Light is on already, or there is a view without light.</exception>
    public void EnableLight(LightPropsResolver light)
    {
        ArgumentNullException.ThrowIfNull(light);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Light is not null)
        {
            throw new InvalidOperationException("Light is already enabled.");
        }

        if (_viewer is not null)
        {
            throw new InvalidOperationException("Enable light before the view is created.");
        }

        // The streamer has its own limit, which grows with the number of focuses.
        Light = new VoxelLightField(Voxels, Voxels.Layout, new SafeLight(light, _log).Resolve, new LightSettings(MaxColumns: int.MaxValue), Jobs, _log);
        _missing = true;
    }

    /// <summary>
    /// Light of a cell, 0 to 15 each. False: light is not enabled, or the column or one of its 8 neighbours, whose light reaches
    /// into it, is not solved yet, so rules should not decide now. After an edit it gives the old light until a pump has solved
    /// the new one.
    /// </summary>
    public bool TryGetLight(Int3 cell, out int sky, out int block)
    {
        if (Light is null || !Light.IsAreaLit(cell.X >> 4, cell.Z >> 4))
        {
            (sky, block) = (0, 0);
            return false;
        }

        byte light = Light.LightAt(cell);
        (sky, block) = (light & 15, light >> 4);
        return true;
    }

    /// <summary>Solves all light anew, for changed data behind the light delegate.</summary>
    internal void ResetLight()
    {
        Light?.Clear();
        ForgetLightEdits();
        foreach (KeyValuePair<long, StreamColumn> entry in _columns)
        {
            entry.Value.HoldsLight = false;
            entry.Value.BesideDropped = false;
        }

        _lightBusy = false;
        _lightWaits = Light is not null;
        _missing = true;
    }

    /// <summary>Passes an edit on to the light.</summary>
    internal void OnCellEdited(Int3 cell) => OnCellsEdited(cell, 1);

    /// <summary>Passes an edit of <paramref name="count"/> cells on to the light, counted upwards from the lowest one.</summary>
    internal void OnCellsEdited(Int3 bottom, int count)
    {
        if (Light is null)
        {
            return;
        }

        int cx = bottom.X >> 4, cz = bottom.Z >> 4;
        if (!Light.IsColumnLit(cx, cz) && IsBesideDropped(cx, cz))
        {
            // A neighbour may still have light from the time when this column was lit, and the solver does not know. Columns
            // that are not lit have none, so their solves go on. Otherwise edits in turn here and next door would each cancel
            // what the other waits for, and neither column would ever be lit.
            Relight(cx, cz, all: false);
        }

        if (!_columns.TryGetValue(MathX.Pack(cx, cz), out StreamColumn? column) || !column.HoldsLight)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            Light.OnCellChanged(new Int3(bottom.X, bottom.Y + i, bottom.Z));
        }

        _lightBusy = true;
        if (!column.LightEdited)
        {
            column.LightEdited = true;
            _lightEdits.Add(column);
        }
    }

    /// <summary>Requests the light of a column in reach that has none, unless enough others wait already.</summary>
    private void RequestLight(StreamColumn column)
    {
        // The solver reads the cells of the column itself, and of neighbours only once they have their own light.
        if (!IsReadable(column.Cx, column.Cz))
        {
            _missing = true;
            return;
        }

        // While there are too many, because a focus moved far and the old columns are not dropped yet, new ones wait.
        int limit = _focuses.Count * ColumnsWithin(MaxRadius + _margin + LightRing);
        if (_unlit.Count >= MaxLightQueue || Light!.ColumnCount >= limit)
        {
            _missing = true;
            _lightWaits = true;
            return;
        }

        Light.RequestColumn(column.Cx, column.Cz);
        column.HoldsLight = true;
        _lightBusy = true;
        if (!column.Unlit)
        {
            column.Unlit = true;
            _unlit.Add(column);
        }
    }

    /// <summary>Takes the columns off the list whose light is solved or dropped.</summary>
    private void CountUnlit()
    {
        int kept = 0;
        for (int i = 0; i < _unlit.Count; i++)
        {
            StreamColumn column = _unlit[i];
            column.Unlit = column.HoldsLight && !Light!.IsColumnLit(column.Cx, column.Cz);
            if (column.Unlit)
            {
                _unlit[kept++] = column;
            }
        }

        _unlit.RemoveRange(kept, _unlit.Count - kept);
    }

    private void DropLight(StreamColumn column)
    {
        if (!column.HoldsLight)
        {
            return;
        }

        Light!.ReleaseColumn(column.Cx, column.Cz);
        column.HoldsLight = false;
        column.BesideDropped = false;
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (_columns.TryGetValue(MathX.Pack(column.Cx + dx, column.Cz + dz), out StreamColumn? neighbour) && Light.IsColumnLit(neighbour.Cx, neighbour.Cz))
                {
                    neighbour.BesideDropped = true;
                }
            }
        }
    }

    private bool IsBesideDropped(int cx, int cz)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (_columns.TryGetValue(MathX.Pack(cx + dx, cz + dz), out StreamColumn? column) && column.BesideDropped)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Solves the light of a column and its 8 neighbours anew and tells the view. Light reaches 15 cells, so nothing outside of
    /// these columns depends on the one in the middle.
    /// </summary>
    /// <param name="centerX">Column x.</param>
    /// <param name="centerZ">Column z.</param>
    /// <param name="all">False: only what is lit. Solves that wait or run go on, so the solver must get to know their edits.</param>
    private void Relight(int centerX, int centerZ, bool all = true)
    {
        _relight.Clear();
        _relight.Add((centerX, centerZ));
        for (int i = 0; i < _relight.Count; i++)
        {
            (int cx, int cz) = _relight[i];
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (_columns.TryGetValue(MathX.Pack(cx + dx, cz + dz), out StreamColumn? column)
                        && (all || Light!.IsColumnLit(column.Cx, column.Cz)))
                    {
                        _lightWaits |= column.HoldsLight;
                        _missing = true;
                        DropLight(column);
                    }

                    // The view may still have a column that is dropped here already.
                    _viewer?.ColumnStale(cx + dx, cz + dz);
                }
            }

            // The solver forgets its work in dropped columns. Old light of an unfinished edit that reaches into them would
            // stay in the columns next to them and come back from there, so everything around such an edit goes too.
            for (int e = _lightEdits.Count - 1; e >= 0; e--)
            {
                StreamColumn edited = _lightEdits[e];
                if (Math.Abs((long)edited.Cx - cx) <= 2 && Math.Abs((long)edited.Cz - cz) <= 2
                    && (all || Light!.IsColumnLit(edited.Cx, edited.Cz)))
                {
                    edited.LightEdited = false;
                    _lightEdits.RemoveAt(e);
                    _relight.Add((edited.Cx, edited.Cz));
                }
            }
        }
    }

    /// <summary>The light of a column is about to be dropped. Unfinished edits that reach into it are solved from scratch.</summary>
    private void KeepLightEdits(StreamColumn column)
    {
        for (int e = _lightEdits.Count - 1; e >= 0; e = Math.Min(e, _lightEdits.Count) - 1)
        {
            StreamColumn edited = _lightEdits[e];
            if (Math.Abs(edited.Cx - column.Cx) <= 1 && Math.Abs(edited.Cz - column.Cz) <= 1)
            {
                Relight(edited.Cx, edited.Cz); // takes it, and maybe others, off the list
            }
        }
    }

    private void ForgetLightEdits()
    {
        foreach (StreamColumn column in _lightEdits)
        {
            column.LightEdited = false;
        }

        _lightEdits.Clear();
    }

    /// <summary>True if there is more to do now. Later there may be more, when workers have solved columns.</summary>
    private bool Solve(int visits)
    {
        if (!_lightBusy)
        {
            return false;
        }

        if (Light!.Process(visits) >= visits)
        {
            return true;
        }

        if (Light.IsSettled)
        {
            _lightBusy = false;
            ForgetLightEdits();
        }

        return false;
    }

    /// <summary>Tells the view what changed. Without a view the list is dropped, so that it does not grow.</summary>
    private void ReportLight()
    {
        if (Light is null)
        {
            return;
        }

        _lightChanges.Clear();
        Light.DrainDirtySections(_lightChanges);
        if (_viewer is not null)
        {
            foreach (Int3 section in _lightChanges)
            {
                _viewer.LightChanged(section);
            }
        }
    }
}
