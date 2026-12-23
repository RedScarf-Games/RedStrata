using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>
/// Copies of the cells of chunk columns for jobs that build meshes. All jobs of one update share a copy. A later update makes a
/// new one, because the cells may have changed. Main thread only.
/// </summary>
internal sealed class CapturedColumns(VoxelWorld voxels)
{
    private const int MaxSpare = 64;

    private readonly LongMap<CapturedColumn> _current = new();
    private readonly List<CapturedColumn> _listed = new();
    private readonly Stack<CapturedColumn> _spare = new();

    /// <summary>The cells of a column as they are now, until <see cref="Forget"/>; null if its terrain is not ready.</summary>
    public CapturedColumn? Get(int cx, int cz)
    {
        long key = MathX.Pack(cx, cz);
        if (_current.TryGetValue(key, out CapturedColumn? column))
        {
            return column;
        }

        if (!_spare.TryPop(out column))
        {
            column = new CapturedColumn();
        }

        if (!voxels.TryCaptureColumn(cx, cz, column.Cells))
        {
            _spare.Push(column);
            return null;
        }

        column.Listed = true;
        _current[key] = column;
        _listed.Add(column);
        return column;
    }

    /// <summary>Gives back a column for which <see cref="CapturedColumn.Users"/> was raised.</summary>
    public void Return(CapturedColumn column)
    {
        column.Users--;
        Recycle(column);
    }

    /// <summary>The cells may change from now on. Copies that are in use stay as they are.</summary>
    public void Forget()
    {
        if (_listed.Count == 0)
        {
            return;
        }

        foreach (CapturedColumn column in _listed)
        {
            column.Listed = false;
            Recycle(column);
        }

        _listed.Clear();
        _current.Clear();
    }

    private void Recycle(CapturedColumn column)
    {
        if (column.Listed || column.Users > 0)
        {
            return;
        }

        column.Cells.Clear();
        if (_spare.Count < MaxSpare)
        {
            _spare.Push(column);
        }
    }
}

/// <summary>The cells of one chunk column. A worker may read them while <see cref="Users"/> is raised for it.</summary>
internal sealed class CapturedColumn
{
    public ColumnCells Cells { get; } = new();

    /// <summary>Jobs that read the cells. Main thread only.</summary>
    public int Users { get; set; }

    /// <summary>Known to <see cref="CapturedColumns.Get"/>. Main thread only.</summary>
    public bool Listed { get; set; }

    /// <summary>As <see cref="ColumnCells.TryGetUniform"/>; the section counts from the bottom of the world.</summary>
    public bool TryGetUniform(int section, out CellInfo cell) => Cells.TryGetUniform(section, out cell);

    /// <summary>Writes the 4096 cells of a section, indexed <c>y &lt;&lt; 8 | z &lt;&lt; 4 | x</c>.</summary>
    public void ReadSection(int section, Span<CellInfo> cells) => Cells.ReadSection(section, cells);
}
