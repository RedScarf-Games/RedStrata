using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>
/// Sky and block light for requested columns. Sky light is the low nibble, block light the high nibble.
/// Not thread-safe: one owner thread calls everything. The streamer lets workers solve columns; the light itself belongs to
/// the owner thread all the same. Semantics:
/// <list type="bullet">
/// <item>Above MaxY <see cref="LightAt"/> is 0x0F, below MinY 0, in a column that is not requested 0x0F (avoids black seams).</item>
/// <item>A column is solved in isolation first; light passes between it and its neighbours once that is done.</item>
/// <item><see cref="IsAreaLit"/> requires the column and all 8 neighbours to be requested and lit.</item>
/// <item>When a queue overflows, the affected column is re-solved from scratch once; a second overflow drops entries (degraded accuracy).</item>
/// </list>
/// </summary>
public sealed class VoxelLightField : IVoxelLightQuery
{
    private const int Sky = 0;
    private const int Block = 1;
    private const int Down = 5;

    /// <summary>
    /// Columns that workers may have at a time. The owner thread hands out new ones only once per frame, so this also limits how
    /// many columns are solved per frame. It should not be less than what the streamer requests at a time.
    /// </summary>
    internal const int MaxSlots = 32;

    /// <summary>Visits that starting a job counts as, without what is copied.</summary>
    internal const int StartVisits = 16;

    /// <summary>Bytes of copied edits that count as a visit.</summary>
    private const int CopiedPerVisit = 128;

    /// <summary>Unused storage that is kept: 4 KB per section.</summary>
    private const int MaxSpareSections = 1024;

    /// <summary>Unused columns that are kept.</summary>
    private const int MaxSpareColumns = 1024;

    private static readonly int[] Dx = { 1, -1, 0, 0, 0, 0 };
    private static readonly int[] Dy = { 0, 0, 0, 0, 1, -1 };
    private static readonly int[] Dz = { 0, 0, 1, -1, 0, 0 };

    private readonly IVoxelQuery _world;
    private readonly VoxelWorld? _voxels;
    private readonly LightPropsResolver _props;
    private readonly LightSettings _settings;
    private readonly int _minY;
    private readonly int _maxY;
    private readonly int _sectionCount;
    private readonly int _minSection;
    private readonly LongMap<ColumnLight> _columns = new();
    private readonly EntryRing _add;
    private readonly EntryRing _remove;
    private readonly EntryRing _changes;
    private readonly List<long> _pending = new();
    private int _pendingHead;
    private readonly List<ColumnLight> _seeded = new();
    private readonly List<ColumnLight> _degraded = new();
    private readonly List<Int3> _dirty = new();

    // Pending columns are solved in isolation: on workers, or in the inline slot in any number of steps. Nothing around such a
    // column matters until its result is installed. After an overflow it still has its old light until then, which goes on
    // receiving edits.
    private readonly LightSlot _inline;
    private readonly LightJobs? _jobs;
    private readonly Logger _log;
    private bool _jobFailureLogged;
    private int _solving; // columns that have a slot
    private readonly Stack<byte[]> _spareSections = new();
    private readonly Stack<ColumnLight> _spareColumns = new();
    private long _cacheKey;
    private ColumnLight? _cacheColumn;
    private bool _cacheValid;
    private bool _pulling;
    private int _curX;
    private int _curY;
    private int _curZ;

    /// <summary>Creates a field without columns that does all work in <see cref="Process"/>.</summary>
    public VoxelLightField(IVoxelQuery world, WorldLayout layout, LightPropsResolver props, LightSettings settings)
        : this(world, layout, props, settings, null, Logger.None)
    {
    }

    /// <summary>
    /// Like the public one, but workers solve the columns whose terrain is ready, so they call <paramref name="props"/> too.
    /// </summary>
    internal VoxelLightField(IVoxelQuery world, WorldLayout layout, LightPropsResolver props, LightSettings settings,
        JobScheduler? jobs, Logger log)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(props);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.QueueCapacity < 16 || settings.MaxColumns < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings));
        }

        _world = world;
        _voxels = world as VoxelWorld;
        _props = props;
        _settings = settings;
        _minY = layout.MinY;
        _maxY = layout.MaxY;
        _sectionCount = layout.SectionCount;
        _minSection = MathX.FloorDiv(layout.MinY, WorldLayout.SectionHeight);
        _inline = new LightSlot(_sectionCount, props);
        _jobs = jobs is null || _voxels is null ? null : new LightJobs(jobs, props, _sectionCount, MaxSlots);
        _log = log;
        _add = new EntryRing(settings.QueueCapacity);
        _remove = new EntryRing(settings.QueueCapacity);
        _changes = new EntryRing(Math.Min(settings.QueueCapacity, 1 << 16));
    }

    /// <summary>Number of resident columns.</summary>
    public int ColumnCount => _columns.Count;

    /// <summary>Changes that nobody has drained, for tests.</summary>
    internal int UndrainedCount => _dirty.Count;

    /// <summary>Entries that found a full queue so far, for tests. While it is 0 the light is exact.</summary>
    internal int OverflowCount { get; private set; }

    /// <summary>All requested light is solved. When <see cref="Process"/> has nothing to do, workers may still be at it.</summary>
    internal bool IsSettled =>
        _add.Count + _remove.Count + _changes.Count + _seeded.Count == 0 && !_pulling && !HasQueuedColumns();

    /// <summary>Columns that are being solved in isolation right now, for tests.</summary>
    internal int SolvingCount => _solving;

    /// <summary>The workers' part; null if there is none.</summary>
    internal LightJobs? Jobs => _jobs;

    private static long Key(int cx, int cz) => ((long)cx << 32) | (uint)cz;

    private ColumnLight? ColumnAt(int cx, int cz)
    {
        long key = Key(cx, cz);
        if (_cacheValid && _cacheKey == key)
        {
            return _cacheColumn;
        }

        _columns.TryGetValue(key, out ColumnLight? col);
        _cacheKey = key;
        _cacheColumn = col;
        _cacheValid = true;
        return col;
    }

    private void InvalidateCache()
    {
        _cacheValid = false;
        _cacheColumn = null;
    }

    private byte Raw(ColumnLight col, int x, int y, int z)
    {
        int rel = y - _minY;
        byte[]? sec = col.Sections[rel >> 4];
        if (sec == null)
        {
            return col.Uniform[rel >> 4];
        }

        return sec[((rel & 15) << 8) | ((z & 15) << 4) | (x & 15)];
    }

    /// <inheritdoc />
    public byte LightAt(Int3 cell)
    {
        if (cell.Y >= _maxY)
        {
            return 0x0F;
        }

        if (cell.Y < _minY)
        {
            return 0;
        }

        ColumnLight? col = ColumnAt(cell.X >> 4, cell.Z >> 4);
        return col == null ? (byte)0x0F : Raw(col, cell.X, cell.Y, cell.Z);
    }

    /// <summary>
    /// Copies the light of a section and of one cell around it: 18 x 18 x 18 values as <see cref="LightAt"/> gives them, x first,
    /// then y, then z.
    /// </summary>
    internal void CopyAround(int cx, int sy, int cz, Span<byte> target)
    {
        const int Dim = 18;
        ReadOnlySpan<int> from = [15, 0, 0]; // for the neighbour before, the section itself and the neighbour behind
        ReadOnlySpan<int> to = [0, 1, 17];
        ReadOnlySpan<int> length = [1, 16, 1];
        for (int column = 0; column < 9; column++)
        {
            (int nz, int nx) = (column / 3, column % 3);
            ColumnLight? col = ColumnAt(cx + nx - 1, cz + nz - 1);
            for (int ny = 0; ny < 3; ny++)
            {
                int y = (sy + ny - 1) * 16;
                int s = (y - _minY) >> 4;
                byte uniform = y >= _maxY ? (byte)0x0F : y < _minY ? (byte)0 : col is null ? (byte)0x0F : col.Uniform[s];
                byte[]? section = y >= _maxY || y < _minY ? null : col?.Sections[s];
                for (int z = 0; z < length[nz]; z++)
                {
                    for (int row = 0; row < length[ny]; row++)
                    {
                        Span<byte> line = target.Slice(to[nx] + ((to[ny] + row) * Dim) + ((to[nz] + z) * Dim * Dim), length[nx]);
                        if (section is null)
                        {
                            line.Fill(uniform);
                        }
                        else
                        {
                            section.AsSpan(((from[ny] + row) << 8) | ((from[nz] + z) << 4) | from[nx], length[nx]).CopyTo(line);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Sky light 0..15 of a cell (see <see cref="LightAt"/> for out-of-range rules).</summary>
    public int SkyLight(Int3 cell) => LightAt(cell) & 15;

    /// <summary>Block light 0..15 of a cell.</summary>
    public int BlockLight(Int3 cell) => LightAt(cell) >> 4;

    /// <summary>Queues an initial solve of the column. Ignored when already requested or at <see cref="LightSettings.MaxColumns"/>.</summary>
    public void RequestColumn(int cx, int cz)
    {
        long key = Key(cx, cz);
        if (_columns.ContainsKey(key) || _columns.Count >= _settings.MaxColumns)
        {
            return;
        }

        if (!_spareColumns.TryPop(out ColumnLight? col))
        {
            col = new ColumnLight(_sectionCount);
        }

        col.Queued = true;
        _columns[key] = col;
        InvalidateCache();
        _pending.Add(key);
    }

    /// <summary>Frees the column storage.</summary>
    public void ReleaseColumn(int cx, int cz)
    {
        long key = Key(cx, cz);
        if (_columns.TryGetValue(key, out ColumnLight? col))
        {
            _columns.Remove(key);
            InvalidateCache();
            StopSolving(col); // if it is requested again, it is in the pending list again
            _seeded.Remove(col);
            if (col.Degraded)
            {
                _degraded.Remove(col);
            }

            Recycle(col);
        }
    }

    /// <summary>True when the initial solve of the column finished.</summary>
    public bool IsColumnLit(int cx, int cz) => _columns.TryGetValue(Key(cx, cz), out ColumnLight? c) && c.Lit;

    /// <summary>True when the column and all 8 neighbours are requested and lit.</summary>
    public bool IsAreaLit(int cx, int cz)
    {
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (!IsColumnLit(cx + dx, cz + dz))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Drops all columns, queues and dirty state.</summary>
    public void Clear()
    {
        foreach (KeyValuePair<long, ColumnLight> entry in _columns)
        {
            StopSolving(entry.Value);
            Recycle(entry.Value);
        }

        _columns.Clear();
        _pending.Clear();
        _pendingHead = 0;
        _seeded.Clear();
        _degraded.Clear();
        _dirty.Clear();
        _add.Clear();
        _remove.Clear();
        _changes.Clear();
        _pulling = false;
        InvalidateCache();
    }

    /// <summary>
    /// Queues an incremental update after the cell's material changed. A column that is not solved yet needs none, because it is
    /// read later. If it is just being solved, the update is made as soon as the result is there.
    /// </summary>
    public void OnCellChanged(Int3 cell)
    {
        if (cell.Y < _minY || cell.Y >= _maxY)
        {
            return;
        }

        ColumnLight? col = ColumnAt(cell.X >> 4, cell.Z >> 4);
        if (col == null)
        {
            return;
        }

        if (col.Slot is { } slot)
        {
            if (slot.Edits.Count == LightSlot.MaxEdits)
            {
                long key = slot.Key;
                StopSolving(col);
                PutPendingFirst(key);
            }
            else if (!slot.Edits.Contains(cell))
            {
                slot.Edits.Add(cell);
            }
        }

        if (!col.Active)
        {
            return;
        }

        if (!_changes.Enqueue(cell.X, cell.Y, cell.Z, 0))
        {
            Overflow(cell.X, cell.Z);
        }
    }

    /// <summary>Appends (cx, sy, cz) of sections whose light, or the light of a cell next to them (diagonals included), changed since the last drain, once each.</summary>
    public int DrainDirtySections(List<Int3> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        int added = 0;
        for (int i = 0; i < _dirty.Count; i++)
        {
            Int3 d = _dirty[i];
            if (_columns.TryGetValue(Key(d.X, d.Z), out ColumnLight? col) && col.Dirty[d.Y - _minSection])
            {
                col.Dirty[d.Y - _minSection] = false;
                output.Add(d);
                added++;
            }
        }

        _dirty.Clear();
        return added;
    }

    private void MarkDirty(ColumnLight col, int cx, int cz, int s)
    {
        if (!col.Dirty[s])
        {
            col.Dirty[s] = true;
            _dirty.Add(new Int3(cx, s + _minSection, cz));
        }
    }

    /// <summary>
    /// Marks every section that touches a changed cell on a section border, those across an edge or a corner included:
    /// smooth lighting averages the light of diagonal cells too.
    /// </summary>
    private void MarkSections(int x, int rel, int z)
    {
        int minS = Math.Max((rel - 1) >> 4, 0), maxS = Math.Min((rel + 1) >> 4, _sectionCount - 1);
        for (int cz = (z - 1) >> 4; cz <= (z + 1) >> 4; cz++)
        {
            for (int cx = (x - 1) >> 4; cx <= (x + 1) >> 4; cx++)
            {
                if (_columns.TryGetValue(Key(cx, cz), out ColumnLight? col))
                {
                    for (int s = minS; s <= maxS; s++)
                    {
                        MarkDirty(col, cx, cz, s);
                    }
                }
            }
        }
    }

    private void SetChannel(ColumnLight col, int x, int y, int z, int ch, int level)
    {
        int rel = y - _minY;
        int s = rel >> 4;
        int lx = x & 15;
        int ly = rel & 15;
        int lz = z & 15;
        byte[]? sec = col.Sections[s];
        byte cur = sec == null ? col.Uniform[s] : sec[(ly << 8) | (lz << 4) | lx];
        byte nv = ch == Sky ? (byte)((cur & 0xF0) | level) : (byte)((cur & 0x0F) | (level << 4));
        if (nv == cur)
        {
            return;
        }

        if (sec == null)
        {
            sec = RentSection();
            Array.Fill(sec, col.Uniform[s]);
            col.Sections[s] = sec;
        }

        sec[(ly << 8) | (lz << 4) | lx] = nv;
        int cx = x >> 4;
        int cz = z >> 4;
        MarkDirty(col, cx, cz, s);
        if (lx is 0 or 15 || ly is 0 or 15 || lz is 0 or 15)
        {
            MarkSections(x, rel, z);
        }
    }

    private static int Channel(byte raw, int ch) => ch == Sky ? raw & 15 : raw >> 4;

    private LightProps PropsAt(int x, int y, int z)
    {
        CellInfo cell = _world.Cell(new Int3(x, y, z));
        return LightProps.Of(_props, in cell);
    }

    private static int Spread(int ch, int level, bool flowsDown, int opacity)
    {
        if (ch == Sky && flowsDown && level == 15 && opacity == 0)
        {
            return 15;
        }

        int next = level - (opacity > 1 ? opacity : 1);
        return next > 0 ? next : 0;
    }

    private void Enqueue(EntryRing ring, int x, int y, int z, int v)
    {
        if (!ring.Enqueue(x, y, z, v))
        {
            Overflow(x, z);
        }
    }

    private void Overflow(int x, int z)
    {
        OverflowCount++;
        int cx = x >> 4;
        int cz = z >> 4;
        ColumnLight? col = ColumnAt(cx, cz);
        if (col == null || col.Queued || col.Degraded)
        {
            return;
        }

        QueueReset(col, cx, cz);

        // Neighbours may hold stale light derived from this column; the re-seed would pull it back in.
        for (int d = 0; d < 4; d++)
        {
            int ncx = cx + Dx[d];
            int ncz = cz + Dz[d];
            ColumnLight? ncol = ColumnAt(ncx, ncz);
            if (ncol == null || !ncol.Active || ncol.Degraded)
            {
                continue;
            }

            QueueReset(ncol, ncx, ncz);
        }
    }

    private void QueueReset(ColumnLight col, int cx, int cz)
    {
        col.NeedReset = true;
        col.Lit = false;
        if (!col.Queued)
        {
            col.Queued = true;
            _pending.Add(Key(cx, cz));
        }
    }

    /// <summary>
    /// Runs queued work for at most about <paramref name="maxCellVisits"/> cell visits and resumes on the next call.
    /// Returns the visits used; if they are fewer, there is nothing to do now, but workers may still be solving columns.
    /// </summary>
    public int Process(int maxCellVisits)
    {
        int visits = 0;
        while (visits < maxCellVisits)
        {
            if (_remove.Count > 0)
            {
                StepRemove();
                visits++;
            }
            else if (_pulling)
            {
                _pulling = false;
                PullIntoChanged();
                visits++;
            }
            else if (_add.Count > 0)
            {
                StepAdd();
                visits++;
            }
            else if (_seeded.Count > 0)
            {
                FinishSeeded();
            }
            else if (_changes.Count > 0)
            {
                StartChange();
                visits++;
            }
            else if (_jobs is not null && _jobs.TryTakeFinished(out LightSlot? slot))
            {
                visits += TakeResult(slot!);
            }
            else if (_inline.Column is not null)
            {
                visits += _inline.Solver.Done ? Install(_inline) : SolveInline(maxCellVisits - visits);
            }
            else if ((_jobs is null || _jobs.HasFree) && TryTakePending(out long key))
            {
                visits += StartSolving(key);
            }
            else
            {
                break;
            }
        }

        return visits;
    }

    private bool TryTakePending(out long key)
    {
        while (_pendingHead < _pending.Count)
        {
            key = _pending[_pendingHead++];
            if (_pendingHead == _pending.Count)
            {
                _pending.Clear();
                _pendingHead = 0;
            }

            // A column that was released and requested again is in the list twice.
            if (_columns.TryGetValue(key, out ColumnLight? col) && col.Queued && col.Slot is null)
            {
                return true;
            }
        }

        key = 0;
        return false;
    }

    private bool HasQueuedColumns()
    {
        if (_solving > 0)
        {
            return true;
        }

        for (int i = _pendingHead; i < _pending.Count; i++)
        {
            if (_columns.TryGetValue(_pending[i], out ColumnLight? col) && col.Queued)
            {
                return true;
            }
        }

        return false;
    }

    private void FinishSeeded()
    {
        for (int i = 0; i < _seeded.Count; i++)
        {
            ColumnLight col = _seeded[i];
            if (!col.Queued)
            {
                col.Lit = true;
            }
        }

        // Re-solves finished: later overflows may re-solve again. Clearing only once all queued work has
        // drained keeps columns from re-solving each other forever within one Process run.
        if (_degraded.Count > 0 && _changes.Count == 0 && !HasQueuedColumns())
        {
            for (int i = 0; i < _degraded.Count; i++)
            {
                _degraded[i].Degraded = false;
            }

            _degraded.Clear();
        }

        _seeded.Clear();
    }

    private void StepAdd()
    {
        _add.Dequeue(out int x, out int y, out int z, out int v);
        int ch = v >> 8;
        ColumnLight? col = ColumnAt(x >> 4, z >> 4);
        if (col == null || !col.Active)
        {
            return;
        }

        int level = Channel(Raw(col, x, y, z), ch);
        if (level <= 1)
        {
            return;
        }

        for (int d = 0; d < 6; d++)
        {
            int nx = x + Dx[d];
            int ny = y + Dy[d];
            int nz = z + Dz[d];
            if (ny < _minY || ny >= _maxY)
            {
                continue;
            }

            ColumnLight? ncol = ColumnAt(nx >> 4, nz >> 4);
            if (ncol == null || !ncol.Active)
            {
                continue;
            }

            int current = Channel(Raw(ncol, nx, ny, nz), ch);
            if (Spread(ch, level, d == Down, 0) <= current)
            {
                continue; // reading the cell costs more than all the rest
            }

            int nv = Spread(ch, level, d == Down, PropsAt(nx, ny, nz).Opacity);
            if (nv > current)
            {
                SetChannel(ncol, nx, ny, nz, ch, nv);
                Enqueue(_add, nx, ny, nz, nv | (ch << 8));
            }
        }
    }

    private void StepRemove()
    {
        _remove.Dequeue(out int x, out int y, out int z, out int v);
        int ch = v >> 8;
        int level = v & 0xFF;
        for (int d = 0; d < 6; d++)
        {
            int nx = x + Dx[d];
            int ny = y + Dy[d];
            int nz = z + Dz[d];
            if (ny < _minY || ny >= _maxY)
            {
                continue;
            }

            ColumnLight? ncol = ColumnAt(nx >> 4, nz >> 4);
            if (ncol == null || !ncol.Active)
            {
                continue;
            }

            int l = Channel(Raw(ncol, nx, ny, nz), ch);
            if (l == 0)
            {
                continue;
            }

            if (l < level || (ch == Sky && d == Down && level == 15 && l == 15))
            {
                SetChannel(ncol, nx, ny, nz, ch, 0);
                Enqueue(_remove, nx, ny, nz, l | (ch << 8));
                if (ch == Block)
                {
                    int e = PropsAt(nx, ny, nz).Emission;
                    if (e > 0)
                    {
                        SetChannel(ncol, nx, ny, nz, Block, e);
                        Enqueue(_add, nx, ny, nz, e | (Block << 8));
                    }
                }
            }
            else
            {
                Enqueue(_add, nx, ny, nz, l | (ch << 8));
            }
        }
    }

    private void StartChange()
    {
        _changes.Dequeue(out int x, out int y, out int z, out _);
        ColumnLight? col = ColumnAt(x >> 4, z >> 4);
        if (col == null || !col.Active)
        {
            return;
        }

        _curX = x;
        _curY = y;
        _curZ = z;
        byte raw = Raw(col, x, y, z);
        for (int ch = 0; ch < 2; ch++)
        {
            int l = Channel(raw, ch);
            if (l > 0)
            {
                SetChannel(col, x, y, z, ch, 0);
                Enqueue(_remove, x, y, z, l | (ch << 8));
            }
        }

        _pulling = true;
    }

    private void PullIntoChanged()
    {
        ColumnLight? col = ColumnAt(_curX >> 4, _curZ >> 4);
        if (col == null || !col.Active)
        {
            return;
        }

        LightProps self = PropsAt(_curX, _curY, _curZ);
        for (int ch = 0; ch < 2; ch++)
        {
            int best = ch == Block ? self.Emission : 0;
            for (int d = 0; d < 6; d++)
            {
                int nx = _curX + Dx[d];
                int ny = _curY + Dy[d];
                int nz = _curZ + Dz[d];
                int nl;
                if (ny >= _maxY)
                {
                    nl = ch == Sky && self.Opacity == 0 ? 15 : 0; // as ColumnSolver sees it
                }
                else if (ny < _minY)
                {
                    nl = 0;
                }
                else
                {
                    ColumnLight? ncol = ColumnAt(nx >> 4, nz >> 4);
                    nl = ncol == null || !ncol.Active ? 0 : Channel(Raw(ncol, nx, ny, nz), ch);
                }

                if (nl > 1)
                {
                    int nv = Spread(ch, nl, d == 4, self.Opacity);
                    if (nv > best)
                    {
                        best = nv;
                    }
                }
            }

            col = ColumnAt(_curX >> 4, _curZ >> 4)!;
            if (best > Channel(Raw(col, _curX, _curY, _curZ), ch))
            {
                SetChannel(col, _curX, _curY, _curZ, ch, best);
                Enqueue(_add, _curX, _curY, _curZ, best | (ch << 8));
            }
        }
    }

    private void ResetStorage(ColumnLight col, int cx, int cz)
    {
        if (!col.NeedReset)
        {
            return;
        }

        col.NeedReset = false;
        col.Degraded = true;
        _degraded.Add(col);
        for (int s = 0; s < _sectionCount; s++)
        {
            ReturnSection(col, s);
            col.Uniform[s] = 0;
            MarkDirty(col, cx, cz, s);
        }
    }

    private byte[] RentSection() => _spareSections.TryPop(out byte[]? section) ? section : new byte[4096];

    private void ReturnSection(ColumnLight col, int s)
    {
        if (col.Sections[s] is { } section)
        {
            col.Sections[s] = null;
            if (_spareSections.Count < MaxSpareSections)
            {
                _spareSections.Push(section);
            }
        }
    }

    /// <summary>Keeps a column that nothing refers to any more for later.</summary>
    private void Recycle(ColumnLight col)
    {
        for (int s = 0; s < _sectionCount; s++)
        {
            ReturnSection(col, s);
        }

        if (_spareColumns.Count < MaxSpareColumns)
        {
            col.Reset();
            _spareColumns.Push(col);
        }
    }

    /// <summary>Starts to solve a pending column in isolation, on a worker if there are any and its terrain is ready.</summary>
    private int StartSolving(long key)
    {
        ColumnLight col = ColumnAt((int)(key >> 32), (int)key)!;
        LightSlot slot = _jobs is null || col.JobFailed ? _inline : _jobs.Rent();
        bool captured = _voxels is not null && _voxels.TryCaptureColumn((int)(key >> 32), (int)key, slot.Cells);
        if (!captured && slot != _inline)
        {
            _jobs!.Return(slot);
            slot = _inline;
        }

        slot.Solver.Begin();
        slot.Captured = captured;
        slot.Key = key;
        slot.Column = col;
        col.Slot = slot;
        _solving++;
        if (slot == _inline)
        {
            return 0; // its first step follows at once
        }

        // The buffers may be larger than what was copied into them now, so this is an upper bound.
        int visits = StartVisits + (int)(slot.Cells.RetainedBytes / CopiedPerVisit);
        _jobs!.Start(slot);
        return visits;
    }

    /// <summary>Forgets the isolated solve of a column, if there is one. A job that is at it gives its slot back later.</summary>
    private void StopSolving(ColumnLight col)
    {
        if (col.Slot is not { } slot)
        {
            return;
        }

        col.Slot = null;
        _solving--;
        if (slot == _inline)
        {
            slot.Clear();
        }
        else
        {
            slot.Column = null;
            slot.Cancelled = true;
        }
    }

    private void PutPendingFirst(long key)
    {
        if (_pendingHead > 0)
        {
            _pending[--_pendingHead] = key;
        }
        else
        {
            _pending.Insert(0, key);
        }
    }

    /// <summary>Installs what a job has solved, or frees its slot if nobody wants it any more.</summary>
    private int TakeResult(LightSlot slot)
    {
        if (slot.Column is { } col && slot.Error is { } error)
        {
            if (!_jobFailureLogged)
            {
                _jobFailureLogged = true;
                _log.Error("A job could not solve the light of a column. The main thread does it instead. This is logged once.", error);
            }

            col.JobFailed = true;
            StopSolving(col);
            PutPendingFirst(slot.Key);
        }

        int visits = slot.Column is null ? 1 : Install(slot);
        _jobs!.Return(slot);
        return visits;
    }

    /// <summary>Goes on with the column in the inline slot.</summary>
    private int SolveInline(int maxVisits)
    {
        ColumnSolver solver = _inline.Solver;
        if (solver.Filled)
        {
            return solver.Solve(maxVisits);
        }

        return _inline.Captured
            ? solver.FillFrom(_inline.Cells, _props, maxVisits)
            : solver.FillLine(_world, _props, (int)(_inline.Key >> 32), (int)_inline.Key, _minY);
    }

    /// <summary>
    /// Takes over the light that was solved in isolation and queues the cells through which light crosses the borders. It runs
    /// only when nothing else is queued.
    /// </summary>
    private int Install(LightSlot slot)
    {
        int cx = (int)(slot.Key >> 32);
        int cz = (int)slot.Key;
        ColumnSolver solver = slot.Solver;
        ColumnLight col = slot.Column!;
        col.JobFailed = false;
        col.Queued = false;
        ResetStorage(col, cx, cz);

        // Neighbours also waiting for a reset must be cleared before this column pulls light across the border.
        for (int d = 0; d < 4; d++)
        {
            int ncx = cx + Dx[d];
            int ncz = cz + Dz[d];
            ColumnLight? ncol = ColumnAt(ncx, ncz);
            if (ncol != null)
            {
                ResetStorage(ncol, ncx, ncz);
            }
        }

        col.Active = true;
        for (int s = 0; s < _sectionCount; s++)
        {
            ReadOnlySpan<byte> light = solver.Section(s);
            if (light.ContainsAnyExcept(light[0]))
            {
                light.CopyTo(col.Sections[s] ??= RentSection());
            }
            else
            {
                ReturnSection(col, s);
                col.Uniform[s] = light[0];
            }
        }

        // Meshes next to this column read its outermost cells.
        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                if (_columns.TryGetValue(Key(cx + dx, cz + dz), out ColumnLight? near))
                {
                    for (int s = 0; s < _sectionCount; s++)
                    {
                        MarkDirty(near, cx + dx, cz + dz, s);
                    }
                }
            }
        }

        for (int d = 0; d < 4; d++)
        {
            ColumnLight? ncol = ColumnAt(cx + Dx[d], cz + Dz[d]);
            if (ncol != null && ncol.Active)
            {
                Exchange(col, ncol, solver, cx, cz, d);
            }
        }

        foreach (Int3 cell in slot.Edits)
        {
            if (!_changes.Enqueue(cell.X, cell.Y, cell.Z, 0))
            {
                Overflow(cell.X, cell.Z);
            }
        }

        _seeded.Add(col);
        col.Slot = null;
        _solving--;
        if (slot == _inline)
        {
            slot.Clear();
        }

        return (_maxY - _minY) * 4; // 64 pairs of cells per layer, 16 of them a visit
    }

    /// <summary>Queues the cells on both sides of a border that make the other side brighter.</summary>
    private void Exchange(ColumnLight col, ColumnLight ncol, ColumnSolver solver, int cx, int cz, int d)
    {
        // The cells of side a have x or z 15 or 0, those of side b the opposite.
        int fixedA = d is 0 or 2 ? 15 : 0;
        int oxA = cx << 4, ozA = cz << 4, oxB = (cx + Dx[d]) << 4, ozB = (cz + Dz[d]) << 4;
        for (int s = 0; s < _sectionCount; s++)
        {
            byte[]? secA = col.Sections[s], secB = ncol.Sections[s];
            byte a = col.Uniform[s], b = ncol.Uniform[s];
            if (secA == null && secB == null && IsLevel(a, b))
            {
                continue;
            }

            for (int i = 0; i < 16; i++)
            {
                int lineA = d < 2 ? (i << 4) | fixedA : (fixedA << 4) | i;
                int lineB = d < 2 ? (i << 4) | (15 - fixedA) : ((15 - fixedA) << 4) | i;
                for (int ly = 0; ly < 16; ly++)
                {
                    a = secA == null ? a : secA[(ly << 8) | lineA];
                    b = secB == null ? b : secB[(ly << 8) | lineB];
                    if (IsLevel(a, b))
                    {
                        continue;
                    }

                    int rel = (s << 4) | ly;
                    for (int ch = 0; ch < 2; ch++)
                    {
                        int la = Channel(a, ch), lb = Channel(b, ch);
                        if (la > lb + 1)
                        {
                            int x = oxB + (lineB & 15), z = ozB + (lineB >> 4);
                            if (Spread(ch, la, false, PropsAt(x, _minY + rel, z).Opacity) > lb)
                            {
                                Enqueue(_add, oxA + (lineA & 15), _minY + rel, ozA + (lineA >> 4), la | (ch << 8));
                            }
                        }
                        else if (lb > la + 1 && Spread(ch, lb, false, solver.OpacityAt((rel << 8) | lineA)) > la)
                        {
                            // If this cell has changed since the solver read it, the edit is repeated and pulls the light in.
                            Enqueue(_add, oxB + (lineB & 15), _minY + rel, ozB + (lineB >> 4), lb | (ch << 8));
                        }
                    }
                }
            }
        }
    }

    /// <summary>Neither side can make the other brighter, whatever is there.</summary>
    private static bool IsLevel(byte a, byte b) =>
        a == b || (Math.Abs((a & 15) - (b & 15)) <= 1 && Math.Abs((a >> 4) - (b >> 4)) <= 1);
}
