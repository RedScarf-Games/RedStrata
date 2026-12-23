using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay;

/// <summary>
/// Takes back earthwork. An action is everything between <see cref="Begin"/> and <see cref="End"/>, for example one stroke of a
/// brush. Call <see cref="Remember"/> before each change of a column, then <see cref="Undo(out int)"/> puts the columns of the last action
/// back, and of the one before it when called again. What else belongs to the action, such as a building, joins it with
/// <see cref="Also"/>.
/// </summary>
/// <remarks>
/// It knows the land and the fluid in it: what <see cref="VoxelWorld.SetSurface"/>, <see cref="VoxelWorld.SetColumn"/>,
/// <see cref="VoxelWorld.Fill"/> and <see cref="VoxelWorld.Excavate"/> do to them. Blocks and objects stay as they are, unless
/// <see cref="Also"/> takes them back. Nothing is saved. Use one for each player: a column that somebody else changed after the action is left alone. Main thread only.
/// </remarks>
public sealed class LandUndo
{
    /// <summary>Bytes counted for a column beside its spans: two arrays, the key and the entry of the table.</summary>
    private const int ColumnBytes = 128;
    private const int SpanBytes = 16;

    /// <summary>Bytes counted for an <see cref="Extra"/>: the entry, the delegate and a small object that it holds.</summary>
    private const int ExtraBytes = 128;

    /// <summary><paramref name="After"/> is null when the land could not be read at the end of the action.</summary>
    private readonly record struct Column(int X, int Z, TerrainSpan[] Before, TerrainSpan[]? After);

    private readonly record struct Extra(int X, int Z, Action Undo);

    private sealed record Step(List<Column> Columns, List<Extra> Extras, long Bytes);

    private readonly GameWorld _world;
    private readonly long _maxBytes;
    private readonly List<Step> _steps = [];
    private readonly Dictionary<(int X, int Z), TerrainSpan[]> _open = [];
    private List<Extra> _openExtras = [];
    private long _bytes;
    private bool _tooLarge;

    /// <summary>Creates an empty history.</summary>
    /// <param name="world">World whose land is changed.</param>
    /// <param name="maxBytes">
    /// Memory it may take, about 200 bytes for a column and 128 for each <see cref="Also"/>. The oldest actions go first. An action that is larger by itself cannot be
    /// undone, and neither can those before it.
    /// </param>
    public LandUndo(GameWorld world, int maxBytes = 16 * 1024 * 1024)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        _world = world;
        _maxBytes = maxBytes;
    }

    /// <summary>An action is going on.</summary>
    public bool Recording { get; private set; }

    /// <summary>Actions that can be undone.</summary>
    public int Count => _steps.Count;

    /// <summary>There is an action to undo, and none is going on.</summary>
    public bool CanUndo => !Recording && _steps.Count != 0;

    /// <summary>Begins an action. One that is still going on ends.</summary>
    public void Begin()
    {
        End();
        Recording = true;
    }

    /// <summary>
    /// Keeps a column as it is now, if this action has not kept it yet. False when its region is not loaded: do not change it then.
    /// </summary>
    /// <exception cref="InvalidOperationException">No action is going on.</exception>
    public bool Remember(int x, int z)
    {
        if (!Recording) throw new InvalidOperationException("Call Begin before Remember.");
        if (!IsLoaded(x, z)) return false;
        if (_tooLarge || _open.ContainsKey((x, z))) return true;
        TerrainSpan[] before = _world.Voxels.ColumnSpans(x, z);
        _open.Add((x, z), before);
        Grow(Size(before));
        return true;
    }

    /// <summary>
    /// Lets the action take back something of the game too, such as a building or a road. <see cref="Undo(out int)"/> calls
    /// <paramref name="undo"/> after it has put the land back, the last one first, and only with the region of the column in
    /// memory. When the action is forgotten, <paramref name="undo"/> is forgotten with it and never called.
    /// </summary>
    /// <param name="x">Column where it is.</param>
    /// <param name="z">Column where it is.</param>
    /// <param name="undo">
    /// Takes it back, once. It may change land, but must not use this object. What it holds counts as 128 bytes.
    /// </param>
    /// <exception cref="InvalidOperationException">No action is going on.</exception>
    public void Also(int x, int z, Action undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        if (!Recording) throw new InvalidOperationException("Call Begin before Also.");
        if (_tooLarge) return;
        _openExtras.Add(new Extra(x, z, undo));
        Grow(ExtraBytes);
    }

    /// <summary>
    /// Ends the action. Call it right after its last change, because what is there now counts as the work of the action. Does
    /// nothing when none is going on.
    /// </summary>
    /// <returns>
    /// False when the action was too large and cannot be undone, and neither can those before it. Tell the player. True
    /// otherwise, also when nothing changed.
    /// </returns>
    public bool End()
    {
        if (!Recording) return true;
        Recording = false;
        if (_tooLarge)
        {
            _tooLarge = false;
            return false;
        }

        var columns = new List<Column>(_open.Count);
        long bytes = 0;
        foreach (((int x, int z), TerrainSpan[] before) in _open)
        {
            _bytes -= Size(before);

            // During a long action the region may have left memory.
            TerrainSpan[]? after = Load(x, z) ? _world.Voxels.ColumnSpans(x, z) : null;
            if (after is not null && after.AsSpan().SequenceEqual(before)) continue;
            columns.Add(new Column(x, z, before, after));
            bytes += Size(before) + (SpanBytes * (after?.Length ?? 0));
        }

        _open.Clear();
        List<Extra> extras = _openExtras;
        if (columns.Count == 0 && extras.Count == 0) return true;
        _openExtras = [];
        bytes += (long)ExtraBytes * extras.Count; // counted already, but the step keeps the whole number
        _bytes -= (long)ExtraBytes * extras.Count;
        _steps.Add(new Step(columns, extras, bytes));
        _bytes += bytes;
        DropOldest();
        return _steps.Count != 0;
    }

    /// <summary>
    /// Puts back the columns of the last action. Loads their regions first. Columns whose land changed after the action, and those
    /// in a damaged region, stay as they are. Fluid that flowed in meanwhile is no change; it goes. Then what
    /// <see cref="Also"/> added is taken back. If that throws, the rest of it is left out, and the action is gone.
    /// </summary>
    /// <param name="kept">Columns that stayed as they are, and calls of <see cref="Also"/> for a damaged region.</param>
    /// <returns>
    /// False with nothing changed when there is no action to undo, one is going on, or a region cannot be read right now. In the
    /// last case the action stays, and a later call can work.
    /// </returns>
    public bool Undo(out int kept) => Undo(null, out kept);

    /// <summary>
    /// As <see cref="Undo(out int)"/>, but leaves columns alone that the game wants to keep, for example those under a building that
    /// another player has put there since.
    /// </summary>
    /// <param name="mayChange">
    /// Tells if the column (x, z) may be put back. When it says no, it is asked again after the calls of <see cref="Also"/>, so a
    /// building that the action itself had put there is not in the way.
    /// </param>
    /// <param name="kept">Columns that stayed as they are, and calls of <see cref="Also"/> for a damaged region.</param>
    /// <returns>As <see cref="Undo(out int)"/>.</returns>
    public bool Undo(Func<int, int, bool>? mayChange, out int kept)
    {
        kept = 0;
        if (!CanUndo) return false;
        Step step = _steps[^1];
        foreach (Column column in step.Columns)
        {
            if (!Load(column.X, column.Z) && !IsDamaged(column.X, column.Z)) return false;
        }

        foreach (Extra extra in step.Extras)
        {
            if (!Load(extra.X, extra.Z) && !IsDamaged(extra.X, extra.Z)) return false;
        }

        List<Column>? refused = null;
        foreach (Column column in step.Columns)
        {
            if (mayChange is not null && !mayChange(column.X, column.Z)) (refused ??= []).Add(column);
            else if (!PutBack(in column)) kept++;
        }

        _steps.RemoveAt(_steps.Count - 1);
        _bytes -= step.Bytes;
        for (int i = step.Extras.Count - 1; i >= 0; i--)
        {
            if (IsLoaded(step.Extras[i].X, step.Extras[i].Z)) step.Extras[i].Undo();
            else kept++;
        }

        if (refused is null) return true;
        foreach (Column column in refused)
        {
            if (!mayChange!(column.X, column.Z) || !PutBack(in column)) kept++;
        }

        return true;
    }

    private bool PutBack(in Column column)
    {
        if (!IsLoaded(column.X, column.Z) || !SameLand(_world.Voxels.ColumnSpans(column.X, column.Z), column.After)) return false;
        _world.Voxels.SetColumn(column.X, column.Z, column.Before);
        return true;
    }

    /// <summary>Forgets every action, also one that is going on.</summary>
    public void Clear()
    {
        _steps.Clear();
        _open.Clear();
        _openExtras.Clear();
        _bytes = 0;
        _tooLarge = false;
        Recording = false;
    }

    /// <summary>Counts what the open action took. An action that does not fit without any other is given up.</summary>
    private void Grow(long bytes)
    {
        _bytes += bytes;
        DropOldest();
        if (_bytes <= _maxBytes) return;
        _tooLarge = true;
        _open.Clear();
        _openExtras.Clear();
        _bytes = 0;
    }

    private void DropOldest()
    {
        int count = 0;
        while (count < _steps.Count && _bytes > _maxBytes) _bytes -= _steps[count++].Bytes;
        _steps.RemoveRange(0, count);
    }

    /// <summary>Compares material and height, not fluid. The spans of both cover the whole column.</summary>
    private static bool SameLand(TerrainSpan[] a, TerrainSpan[]? b)
    {
        if (b is null) return false;
        int i = 0;
        int k = 0;
        while (i < a.Length && k < b.Length)
        {
            int top = Math.Min(a[i].Top, b[k].Top);
            byte fillA = a[i].Top == top ? a[i].Fill : (byte)0;
            byte fillB = b[k].Top == top ? b[k].Fill : (byte)0;
            if (a[i].Material != b[k].Material || fillA != fillB) return false;
            if (a[i].Top == top) i++;
            if (b[k].Top == top) k++;
        }

        return true;
    }

    private static long Size(TerrainSpan[] spans) => ColumnBytes + ((long)SpanBytes * spans.Length);

    private bool IsLoaded(int x, int z) => _world.Hosted.IsRegionResident(WorldLayout.RegionOfCell(x, z));

    private bool Load(int x, int z) => IsLoaded(x, z) || _world.Hosted.EnsureRegionLoaded(WorldLayout.RegionOfCell(x, z));

    private bool IsDamaged(int x, int z) => _world.DamagedRegions.Contains(WorldLayout.RegionOfCell(x, z));
}
