using System;
using System.Collections.Generic;

namespace RedStrata.World;

/// <summary>
/// Per-chunk terrain overlay: 256 columns, each with an optional run of sorted, non-overlapping spans stored in a
/// shared pooled arena. A column without a record uses the natural base field. Reverting a column removes its record
/// and returns its arena space to the free list.
/// </summary>
public sealed class ColumnOverlay
{
    public const int Columns = 256;

    private readonly int[] _start = new int[Columns];
    private readonly int[] _count = new int[Columns];
    private ulong[] _arena = new ulong[64];

    // The fill of each span in the arena. Created with the first fill, so an overlay of full cells pays nothing.
    private byte[]? _fills;
    private int _fillCount;
    private int _used;
    // Free ranges, sorted by start, never adjacent (coalesced on release). Grown only when fragmentation demands it.
    private (int Start, int Length)[] _free = new (int Start, int Length)[16];
    private int _freeCount;
    private int _recordCount;

    /// <summary>Number of columns that carry an overlay record.</summary>
    public int RecordCount => _recordCount;

    /// <summary>Arena words currently reserved (live plus free-listed).</summary>
    public int ArenaUsed => _used;

    /// <summary>True when a top cell is partly filled.</summary>
    public bool HasFills => _fillCount > 0;

    public ColumnOverlay()
    {
        Array.Fill(_start, -1);
    }

    public bool HasRecord(int column) => _count[CheckColumn(column)] > 0;

    /// <summary>Spans of a column, or an empty span when the column has no record.</summary>
    public ReadOnlySpan<ulong> GetSpans(int column)
    {
        CheckColumn(column);
        int n = _count[column];
        return n == 0 ? ReadOnlySpan<ulong>.Empty : new ReadOnlySpan<ulong>(_arena, _start[column], n);
    }

    /// <summary><see cref="TerrainSpan.Fill"/> of the spans of a column, or an empty span while <see cref="HasFills"/> is false.</summary>
    public ReadOnlySpan<byte> GetFills(int column)
    {
        CheckColumn(column);
        int n = _count[column];
        return n == 0 || _fillCount == 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>(_fills, _start[column], n);
    }

    /// <summary>
    /// Sets the fill of a full span. False, with nothing changed, when <paramref name="fill"/> is 0, the span has one, is air, or
    /// has land on it.
    /// </summary>
    internal bool TrySetFill(int column, int index, byte fill)
    {
        ReadOnlySpan<ulong> spans = GetSpans(column);
        var span = new TerrainSpan(spans[index]);
        if (fill == 0 || span.Material.IsAir) return false;
        if (index + 1 < spans.Length && new TerrainSpan(spans[index + 1]) is var next && next.Bottom == span.Top && !next.Material.IsAir) return false;
        int at = _start[column] + index;
        if (_fills is not null && _fills.Length > at && _fills[at] != 0) return false;
        if (_fills is null) _fills = new byte[_arena.Length];
        else if (_fills.Length < _arena.Length) Array.Resize(ref _fills, _arena.Length);
        _fills[at] = fill;
        _fillCount++;
        return true;
    }

    /// <summary>
    /// Replaces a column's spans. Spans must be sorted by bottom, non-overlapping and non-empty. An empty set removes
    /// the record (the column reverts to the natural field).
    /// </summary>
    public void SetSpans(int column, ReadOnlySpan<TerrainSpan> spans)
    {
        CheckColumn(column);
        ValidateSorted(spans);
        Release(column);
        if (spans.IsEmpty) return;

        int start = Allocate(spans.Length);
        for (int i = 0; i < spans.Length; i++)
        {
            _arena[start + i] = spans[i].Raw;
            if (spans[i].Fill != 0)
            {
                _fills ??= new byte[_arena.Length];
                _fillCount++;
            }
        }

        if (_fills is not null)
        {
            if (_fills.Length < _arena.Length) Array.Resize(ref _fills, _arena.Length);
            for (int i = 0; i < spans.Length; i++) _fills[start + i] = spans[i].Fill;
        }

        _start[column] = start;
        _count[column] = spans.Length;
        _recordCount++;
    }

    /// <summary>Removes the column record, reverting it to the natural field.</summary>
    public void Remove(int column)
    {
        CheckColumn(column);
        Release(column);
    }

    /// <summary>Returns the span covering y in a column, if the column has an overlay that covers y.</summary>
    public bool TryGetSpanAt(int column, int y, out TerrainSpan span)
    {
        ReadOnlySpan<ulong> spans = GetSpans(column);
        for (int i = 0; i < spans.Length; i++)
        {
            var s = new TerrainSpan(spans[i]);
            if (y < s.Bottom) break;
            if (s.Contains(y))
            {
                span = _fillCount == 0 ? s : s.WithFill(_fills![_start[column] + i]);
                return true;
            }
        }
        span = default;
        return false;
    }

    private void Release(int column)
    {
        int n = _count[column];
        if (n == 0) return;
        if (_fillCount > 0)
        {
            foreach (byte fill in GetFills(column))
            {
                if (fill != 0) _fillCount--;
            }
        }

        AddFree(_start[column], n);
        _start[column] = -1;
        _count[column] = 0;
        _recordCount--;
    }

    private void AddFree(int start, int len)
    {
        int i = 0;
        while (i < _freeCount && _free[i].Start < start) i++;

        if (i > 0 && _free[i - 1].Start + _free[i - 1].Length == start)
        {
            start = _free[i - 1].Start;
            len += _free[i - 1].Length;
            RemoveFreeAt(--i);
        }
        if (i < _freeCount && start + len == _free[i].Start)
        {
            len += _free[i].Length;
            RemoveFreeAt(i);
        }

        // A range touching the arena end is returned to the bump region instead of the free list.
        if (start + len == _used)
        {
            _used = start;
            while (_freeCount > 0 && _free[_freeCount - 1].Start + _free[_freeCount - 1].Length == _used)
            {
                _used = _free[_freeCount - 1].Start;
                _freeCount--;
            }
            return;
        }

        if (_freeCount == _free.Length) Array.Resize(ref _free, _free.Length * 2);
        Array.Copy(_free, i, _free, i + 1, _freeCount - i);
        _free[i] = (start, len);
        _freeCount++;
    }

    private void RemoveFreeAt(int index)
    {
        _freeCount--;
        Array.Copy(_free, index + 1, _free, index, _freeCount - index);
    }

    private int Allocate(int length)
    {
        for (int i = 0; i < _freeCount; i++)
        {
            var (start, len) = _free[i];
            if (len < length) continue;
            if (len == length) RemoveFreeAt(i);
            else _free[i] = (start + length, len - length);
            return start;
        }

        if (_used + length > _arena.Length)
        {
            int newSize = Math.Max(_arena.Length * 2, _used + length);
            Array.Resize(ref _arena, newSize);
        }
        int at = _used;
        _used += length;
        return at;
    }

    private static int CheckColumn(int column)
    {
        if ((uint)column >= Columns) throw new ArgumentOutOfRangeException(nameof(column));
        return column;
    }

    internal static void ValidateSorted(ReadOnlySpan<TerrainSpan> spans)
    {
        // Spans may start anywhere in the signed Y range (down to TerrainSpan.MinY), so the sentinel must be the minimum.
        int prevTop = int.MinValue;
        foreach (var s in spans)
        {
            if (s.Bottom >= s.Top) throw new ArgumentException("Empty span in overlay.");
            if (s.Bottom < prevTop) throw new ArgumentException("Overlay spans overlap or are unsorted.");
            prevTop = s.Top;
        }
    }
}
