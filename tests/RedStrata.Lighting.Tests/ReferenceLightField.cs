using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

/// <summary>
/// The light solver as it was before columns were solved in isolation: one cell at a time, straight from the world. Tests
/// compare against it. Do not change it together with <see cref="VoxelLightField"/>.
/// </summary>
internal sealed class ReferenceLightField : IVoxelLightQuery
{
    private const int Sky = 0;
    private const int Block = 1;
    private const int Down = 5;
    private const int LineCount = 256;

    private static readonly int[] Dx = { 1, -1, 0, 0, 0, 0 };
    private static readonly int[] Dy = { 0, 0, 0, 0, 1, -1 };
    private static readonly int[] Dz = { 0, 0, 1, -1, 0, 0 };

    private readonly IVoxelQuery _world;
    private readonly LightPropsResolver _props;
    private readonly LightSettings _settings;
    private readonly int _minY;
    private readonly int _maxY;
    private readonly int _sectionCount;
    private readonly int _minSection;
    private readonly LongMap<ReferenceColumn> _columns = new();
    private readonly ReferenceRing _add;
    private readonly ReferenceRing _remove;
    private readonly ReferenceRing _changes;
    private readonly List<long> _pending = new();
    private int _pendingHead;
    private readonly List<ReferenceColumn> _seeded = new();
    private readonly List<ReferenceColumn> _degraded = new();
    private readonly List<Int3> _dirty = new();

    // The pending column whose cells are being read, 256 vertical lines in any number of steps. Nothing is written into the
    // column before all of them are read, so the solver does not notice how the reading was divided.
    private readonly bool[] _lineRead = new bool[LineCount];
    private readonly int[] _lineTop = new int[LineCount];
    private readonly List<int> _emitters = new(); // line | emission << 8 | (y - minY) << 12
    private ReferenceColumn? _reading;
    private long _readingKey;
    private int _linesLeft;
    private int _nextLine;
    private long _cacheKey;
    private ReferenceColumn? _cacheColumn;
    private bool _cacheValid;
    private bool _pulling;
    private int _curX;
    private int _curY;
    private int _curZ;

    public ReferenceLightField(IVoxelQuery world, WorldLayout layout, LightPropsResolver props, LightSettings settings)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(props);
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.QueueCapacity < 16 || settings.MaxColumns < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings));
        }

        _world = world;
        _props = props;
        _settings = settings;
        _minY = layout.MinY;
        _maxY = layout.MaxY;
        _sectionCount = layout.SectionCount;
        _minSection = MathX.FloorDiv(layout.MinY, WorldLayout.SectionHeight);
        _add = new ReferenceRing(settings.QueueCapacity);
        _remove = new ReferenceRing(settings.QueueCapacity);
        _changes = new ReferenceRing(Math.Min(settings.QueueCapacity, 1 << 16));
    }

    /// <summary>Number of resident columns.</summary>
    public int ColumnCount => _columns.Count;

    /// <summary>Changes that nobody has drained, for tests.</summary>
    internal int UndrainedCount => _dirty.Count;

    private static long Key(int cx, int cz) => ((long)cx << 32) | (uint)cz;

    private ReferenceColumn? ColumnAt(int cx, int cz)
    {
        long key = Key(cx, cz);
        if (_cacheValid && _cacheKey == key)
        {
            return _cacheColumn;
        }

        _columns.TryGetValue(key, out ReferenceColumn? col);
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

    private byte Raw(ReferenceColumn col, int x, int y, int z)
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

        ReferenceColumn? col = ColumnAt(cell.X >> 4, cell.Z >> 4);
        return col == null ? (byte)0x0F : Raw(col, cell.X, cell.Y, cell.Z);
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

        var col = new ReferenceColumn(_sectionCount) { Queued = true };
        _columns[key] = col;
        InvalidateCache();
        _pending.Add(key);
    }

    /// <summary>Frees the column storage.</summary>
    public void ReleaseColumn(int cx, int cz)
    {
        long key = Key(cx, cz);
        if (_columns.Remove(key))
        {
            InvalidateCache();
            if (key == _readingKey)
            {
                _reading = null; // if it is requested again, it is in the pending list again
            }
        }
    }

    /// <summary>True when the initial solve of the column finished.</summary>
    public bool IsColumnLit(int cx, int cz) => _columns.TryGetValue(Key(cx, cz), out ReferenceColumn? c) && c.Lit;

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
        _columns.Clear();
        _pending.Clear();
        _pendingHead = 0;
        _seeded.Clear();
        _dirty.Clear();
        _add.Clear();
        _remove.Clear();
        _changes.Clear();
        _pulling = false;
        _reading = null;
        InvalidateCache();
    }

    /// <summary>
    /// Queues an incremental update after the cell's material changed. A column that is not solved yet needs none: the solver
    /// reads it later, or reads the changed part again if it is in the middle of it.
    /// </summary>
    public void OnCellChanged(Int3 cell)
    {
        if (cell.Y < _minY || cell.Y >= _maxY)
        {
            return;
        }

        ReferenceColumn? col = ColumnAt(cell.X >> 4, cell.Z >> 4);
        if (col == null)
        {
            return;
        }

        if (col == _reading)
        {
            ForgetLine(((cell.Z & 15) << 4) | (cell.X & 15));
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
            if (_columns.TryGetValue(Key(d.X, d.Z), out ReferenceColumn? col) && col.Dirty[d.Y - _minSection])
            {
                col.Dirty[d.Y - _minSection] = false;
                output.Add(d);
                added++;
            }
        }

        _dirty.Clear();
        return added;
    }

    private void MarkDirty(ReferenceColumn col, int cx, int cz, int s)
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
                if (_columns.TryGetValue(Key(cx, cz), out ReferenceColumn? col))
                {
                    for (int s = minS; s <= maxS; s++)
                    {
                        MarkDirty(col, cx, cz, s);
                    }
                }
            }
        }
    }

    private void SetChannel(ReferenceColumn col, int x, int y, int z, int ch, int level)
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
            sec = new byte[4096];
            if (col.Uniform[s] != 0)
            {
                Array.Fill(sec, col.Uniform[s]);
            }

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
        LightProps p = _props(in cell);
        return new LightProps(p.Emission > 15 ? (byte)15 : p.Emission, p.Opacity > 15 ? (byte)15 : p.Opacity);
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

    private void Enqueue(ReferenceRing ring, int x, int y, int z, int v)
    {
        if (!ring.Enqueue(x, y, z, v))
        {
            Overflow(x, z);
        }
    }

    private void Overflow(int x, int z)
    {
        int cx = x >> 4;
        int cz = z >> 4;
        ReferenceColumn? col = ColumnAt(cx, cz);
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
            ReferenceColumn? ncol = ColumnAt(ncx, ncz);
            if (ncol == null || !ncol.Active || ncol.Degraded)
            {
                continue;
            }

            QueueReset(ncol, ncx, ncz);
        }
    }

    private void QueueReset(ReferenceColumn col, int cx, int cz)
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
    /// Returns the visits used.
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
            else if (_reading is not null)
            {
                visits += _linesLeft > 0 ? ReadLine() : SeedColumn();
            }
            else if (TryTakePending(out long key))
            {
                StartReading(key);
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

            if (_columns.TryGetValue(key, out ReferenceColumn? col) && col.Queued)
            {
                return true;
            }
        }

        key = 0;
        return false;
    }

    private bool HasQueuedColumns()
    {
        if (_reading is not null)
        {
            return true;
        }

        for (int i = _pendingHead; i < _pending.Count; i++)
        {
            if (_columns.TryGetValue(_pending[i], out ReferenceColumn? col) && col.Queued)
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
            ReferenceColumn col = _seeded[i];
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
        ReferenceColumn? col = ColumnAt(x >> 4, z >> 4);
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

            ReferenceColumn? ncol = ColumnAt(nx >> 4, nz >> 4);
            if (ncol == null || !ncol.Active)
            {
                continue;
            }

            LightProps p = PropsAt(nx, ny, nz);
            int nv = Spread(ch, level, d == Down, p.Opacity);
            if (nv > Channel(Raw(ncol, nx, ny, nz), ch))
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

            ReferenceColumn? ncol = ColumnAt(nx >> 4, nz >> 4);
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
        ReferenceColumn? col = ColumnAt(x >> 4, z >> 4);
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
        ReferenceColumn? col = ColumnAt(_curX >> 4, _curZ >> 4);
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
                    nl = ch == Sky ? 15 : 0;
                }
                else if (ny < _minY)
                {
                    nl = 0;
                }
                else
                {
                    ReferenceColumn? ncol = ColumnAt(nx >> 4, nz >> 4);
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

    private void ResetStorage(ReferenceColumn col, int cx, int cz)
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
            col.Sections[s] = null;
            col.Uniform[s] = 0;
            MarkDirty(col, cx, cz, s);
        }
    }

    private void StartReading(long key)
    {
        _reading = ColumnAt((int)(key >> 32), (int)key)!;
        _readingKey = key;
        _linesLeft = LineCount;
        _nextLine = 0;
        _emitters.Clear();
        Array.Clear(_lineRead);
    }

    /// <summary>Reads the cells of one vertical line: the first opaque cell and the emitters.</summary>
    private int ReadLine()
    {
        while (_lineRead[_nextLine])
        {
            _nextLine = (_nextLine + 1) % LineCount;
        }

        int line = _nextLine;
        int x = ((int)(_readingKey >> 32) << 4) + (line & 15);
        int z = ((int)_readingKey << 4) + (line >> 4);
        int top = _minY - 1;
        for (int y = _maxY - 1; y >= _minY; y--)
        {
            LightProps p = PropsAt(x, y, z);
            if (top < _minY && p.Opacity > 0)
            {
                top = y;
            }

            if (p.Emission > 0)
            {
                _emitters.Add(line | (p.Emission << 8) | ((y - _minY) << 12));
            }
        }

        _lineTop[line] = top;
        _lineRead[line] = true;
        _linesLeft--;
        return _maxY - _minY;
    }

    /// <summary>A cell of the line changed, so it has to be read again.</summary>
    private void ForgetLine(int line)
    {
        if (!_lineRead[line])
        {
            return;
        }

        _lineRead[line] = false;
        _linesLeft++;
        int kept = 0;
        for (int i = 0; i < _emitters.Count; i++)
        {
            if ((_emitters[i] & 0xFF) != line)
            {
                _emitters[kept++] = _emitters[i];
            }
        }

        _emitters.RemoveRange(kept, _emitters.Count - kept);
    }

    /// <summary>Starts the light of the column that has been read.</summary>
    private int SeedColumn()
    {
        int cx = (int)(_readingKey >> 32);
        int cz = (int)_readingKey;
        ReferenceColumn col = _reading!;
        _reading = null;
        col.Queued = false;
        ResetStorage(col, cx, cz);

        // Neighbours also waiting for a reset must be cleared before this column pulls light across the border.
        for (int d = 0; d < 4; d++)
        {
            int ncx = cx + Dx[d];
            int ncz = cz + Dz[d];
            ReferenceColumn? ncol = ColumnAt(ncx, ncz);
            if (ncol != null)
            {
                ResetStorage(ncol, ncx, ncz);
            }
        }

        col.Active = true;
        int[] top = col.SkyTop ??= new int[LineCount];
        int ox = cx << 4;
        int oz = cz << 4;
        int maxTop = _minY - 1;
        for (int i = 0; i < LineCount; i++)
        {
            top[i] = _lineTop[i];
            maxTop = Math.Max(maxTop, top[i]);
        }

        foreach (int emitter in _emitters)
        {
            int x = ox + (emitter & 15), y = _minY + (emitter >> 12), z = oz + ((emitter >> 4) & 15);
            int emission = (emitter >> 8) & 15;
            if (emission > Channel(Raw(col, x, y, z), Block))
            {
                SetChannel(col, x, y, z, Block, emission);
            }

            Enqueue(_add, x, y, z, emission | (Block << 8));
        }

        // Pass B: direct sky light above the first opaque cell.
        for (int s = 0; s < _sectionCount; s++)
        {
            int secMin = _minY + (s << 4);
            if (secMin > maxTop && col.Sections[s] == null)
            {
                if (col.Uniform[s] != 0x0F)
                {
                    col.Uniform[s] = 0x0F;
                    MarkDirty(col, cx, cz, s);
                }

                continue;
            }

            for (int lz = 0; lz < 16; lz++)
            {
                for (int lx = 0; lx < 16; lx++)
                {
                    int t = top[(lz << 4) | lx];
                    int from = t + 1 > secMin ? t + 1 : secMin;
                    for (int y = from; y < secMin + 16; y++)
                    {
                        SetChannel(col, ox + lx, y, oz + lz, Sky, 15);
                    }
                }
            }
        }

        // Seeds: direct-sky cells next to cells that may be darker.
        for (int lz = 0; lz < 16; lz++)
        {
            for (int lx = 0; lx < 16; lx++)
            {
                int t = top[(lz << 4) | lx];
                int hi = t + 1;
                for (int d = 0; d < 4; d++)
                {
                    int nt = NeighbourTop(col, cx, cz, lx + Dx[d], lz + Dz[d], top);
                    if (nt > hi)
                    {
                        hi = nt;
                    }
                }

                if (hi >= _maxY)
                {
                    hi = _maxY - 1;
                }

                for (int y = t + 1; y <= hi; y++)
                {
                    Enqueue(_add, ox + lx, y, oz + lz, 15 | (Sky << 8));
                }
            }
        }

        // Pull light from lit-or-solving neighbours across the four borders.
        for (int d = 0; d < 4; d++)
        {
            int ncx = cx + Dx[d];
            int ncz = cz + Dz[d];
            ReferenceColumn? ncol = ColumnAt(ncx, ncz);
            ReferenceColumn? mine = ncol;
            if (mine == null || !mine.Active)
            {
                continue;
            }

            for (int i = 0; i < 16; i++)
            {
                int wx = d < 2 ? (d == 0 ? (ncx << 4) : (ncx << 4) + 15) : (ncx << 4) + i;
                int wz = d < 2 ? (ncz << 4) + i : (d == 2 ? (ncz << 4) : (ncz << 4) + 15);
                for (int y = _minY; y < _maxY; y++)
                {
                    byte raw = Raw(ncol!, wx, y, wz);
                    if ((raw & 15) > 1)
                    {
                        Enqueue(_add, wx, y, wz, (raw & 15) | (Sky << 8));
                    }

                    if ((raw >> 4) > 1)
                    {
                        Enqueue(_add, wx, y, wz, (raw >> 4) | (Block << 8));
                    }
                }
            }
        }

        for (int s = 0; s < _sectionCount; s++)
        {
            MarkDirty(col, cx, cz, s);
        }

        _seeded.Add(col);
        return LineCount * _sectionCount;
    }

    /// <summary>Sky-top of the neighbouring column position, or a low value when unknown.</summary>
    private int NeighbourTop(ReferenceColumn col, int cx, int cz, int lx, int lz, int[] top)
    {
        if (lx >= 0 && lx < 16 && lz >= 0 && lz < 16)
        {
            return top[(lz << 4) | lx];
        }

        int ncx = cx + (lx < 0 ? -1 : lx > 15 ? 1 : 0);
        int ncz = cz + (lz < 0 ? -1 : lz > 15 ? 1 : 0);
        ReferenceColumn? n = ColumnAt(ncx, ncz);
        if (n == null || !n.Active || n.SkyTop == null)
        {
            return _minY - 1;
        }

        return n.SkyTop[((lz & 15) << 4) | (lx & 15)];
    }
}

/// <summary>Light storage of one 16x16 column. A null section is uniform with the value in <see cref="Uniform"/>.</summary>
internal sealed class ReferenceColumn
{
    public ReferenceColumn(int sectionCount)
    {
        Sections = new byte[sectionCount][];
        Uniform = new byte[sectionCount];
        Dirty = new bool[sectionCount];
    }

    public readonly byte[]?[] Sections;
    public readonly byte[] Uniform;
    public readonly bool[] Dirty;
    /// <summary>Highest opaque y per (z * 16 + x), or MinY - 1; set when seeded.</summary>
    public int[]? SkyTop;
    /// <summary>Seeded: light may be written into this column.</summary>
    public bool Active;
    public bool Lit;
    /// <summary>Waiting in the pending list.</summary>
    public bool Queued;
    public bool NeedReset;
    /// <summary>Being re-solved after an overflow: further overflows drop entries instead of re-solving forever. Cleared when the re-solve finishes.</summary>
    public bool Degraded;
}

/// <summary>Fixed-capacity ring of (x, y, z, value) entries stored in one int array.</summary>
internal sealed class ReferenceRing
{
    private readonly int[] _data;
    private readonly int _capacity;
    private int _head;
    private int _count;

    public ReferenceRing(int capacity)
    {
        _capacity = capacity;
        _data = new int[capacity * 4];
    }

    public int Count => _count;

    public bool Enqueue(int x, int y, int z, int v)
    {
        if (_count == _capacity)
        {
            return false;
        }

        int tail = _head + _count;
        if (tail >= _capacity)
        {
            tail -= _capacity;
        }

        int i = tail * 4;
        _data[i] = x;
        _data[i + 1] = y;
        _data[i + 2] = z;
        _data[i + 3] = v;
        _count++;
        return true;
    }

    public void Dequeue(out int x, out int y, out int z, out int v)
    {
        int i = _head * 4;
        x = _data[i];
        y = _data[i + 1];
        z = _data[i + 2];
        v = _data[i + 3];
        _head++;
        if (_head == _capacity)
        {
            _head = 0;
        }

        _count--;
    }

    public void Clear()
    {
        _head = 0;
        _count = 0;
    }
}
