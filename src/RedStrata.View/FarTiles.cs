using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Collections;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.World;

namespace RedStrata.View;

/// <summary>
/// The tiles of far terrain: which there are, who samples them, and what is shown. Main thread only.
/// </summary>
/// <remarks>
/// The world is a grid of large squares. One is split into four as long as it is wider than its distance allows, and what is left is
/// wanted. While a wanted tile has no mesh yet, the tiles that were there before stay, coarser or finer, and exactly one tile is shown for
/// each place.
/// </remarks>
internal sealed partial class FarTiles : IDisposable
{
    /// <summary>Metres that the focus has to move before other tiles are wanted.</summary>
    public const double Step = 32;

    private const int MaxSpareMeshes = 16;
    private const double RecutSeconds = 0.1;

    private readonly Func<IFarMesh> _createMesh;
    private readonly INearLand _near;
    private readonly JobScheduler _scheduler;
    private readonly FarTerrainOptions _options;
    private readonly Logger _log;
    private readonly FarTileMesher _mesher;
    private readonly int _topLevel;
    private readonly double _maxCoordinate;

    private readonly LongMap<FarTile> _tiles = new();

    // For each place that contains smaller tiles with a mesh: how many.
    private readonly LongMap<int> _readyBelow = new();
    private readonly List<FarTile> _all = new();
    private readonly List<FarTile> _wanted = new(); // most urgent first
    private readonly List<FarTile> _shown = new();
    private readonly Stack<IFarMesh> _spareMeshes = new();
    private readonly Stack<FarSamples> _spareSamples = new();
    private readonly FarJob[] _jobs;
    private readonly uint[] _cut = new uint[FarTile.MaxCells];

    private Double3 _anchor;
    private bool _placed;
    private long _selection;
    private long _arrangement;
    private int _nearRadius;
    private long _coverVersion = -1;
    private int _nextStart;
    private double _uploadMs; // of one mesh, lately
    private bool _waited;
    private bool _selectNext;
    private bool _complete;
    private bool _disposed;

    public FarTiles(Func<IFarMesh> createMesh, INearLand near, FarSource source, JobScheduler scheduler, FarTerrainOptions options)
    {
        _createMesh = createMesh;
        _near = near;
        _scheduler = scheduler;
        _options = options;
        _log = options.Logger ?? Logger.None;
        _mesher = new FarTileMesher(source.Layout);
        while (FarTile.SizeOf(_topLevel) < options.Radius / options.Detail)
        {
            _topLevel++;
        }

        // The columns of all tiles have int coordinates.
        _maxCoordinate = int.MaxValue - options.Radius - (4.0 * FarTile.SizeOf(_topLevel));
        _jobs = new FarJob[Math.Clamp(2 * scheduler.WorkerCount, 2, 16)];
        for (int i = 0; i < _jobs.Length; i++)
        {
            _jobs[i] = new FarJob(source);
        }
    }

    /// <summary>What has to be drawn. Changes with <see cref="ShownVersion"/>.</summary>
    public List<FarTile> Shown => _shown;

    public long ShownVersion => _arrangement;

    /// <summary>Everything wanted is shown as it is now.</summary>
    public bool IsComplete => _complete && !_disposed;

    /// <summary>Bytes of all vertices.</summary>
    public long MeshBytes { get; private set; }

    /// <summary>Tiles that the place of the focus asks for.</summary>
    public int WantedCount => _wanted.Count;

    /// <summary>Uploads and their bytes so far, for tests and measurements.</summary>
    public long UploadCount { get; private set; }

    public long UploadedBytes { get; private set; }

    /// <summary>Those of the uploads that could not wait for the budget, and whose meshes the main thread made.</summary>
    public long UrgentCount { get; private set; }

    /// <summary>Middle of the tiles.</summary>
    public Double3 Center => _anchor;

    /// <summary>Metres from the middle that no tile reaches beyond.</summary>
    public double Reach => _options.Radius + (Math.Sqrt(2) * FarTile.SizeOf(_topLevel));

    public void Update(Double3 focus)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long now = Stopwatch.GetTimestamp();
        bool select = _selectNext, first = !_placed;
        if (double.IsFinite(focus.LengthSquared))
        {
            double x = Math.Clamp(focus.X, -_maxCoordinate, _maxCoordinate), z = Math.Clamp(focus.Z, -_maxCoordinate, _maxCoordinate);
            if (!_placed || Math.Abs(x - _anchor.X) > Step || Math.Abs(z - _anchor.Z) > Step)
            {
                _anchor = new Double3(x, 0, z);
                _placed = select = true;
            }
        }

        if (!_placed)
        {
            return;
        }

        bool covered = _coverVersion != _near.CoverVersion;
        if (covered)
        {
            _coverVersion = _near.CoverVersion;
            select |= _nearRadius != _near.LoadRadius;
            _nearRadius = _near.LoadRadius;
        }

        // Not both in one update, because the viewer often passes a chunk border and moves the anchor at the same time.
        if (select && covered && !first && !_selectNext)
        {
            (_selectNext, select, _complete) = (true, false, false);
        }
        else if (select)
        {
            _selectNext = false;
            Select();
        }

        if (covered)
        {
            CompareCuts();
        }

        if (_complete)
        {
            return;
        }

        FillHoles(now);
        CollectJobs(now);
        if (Upload(now) || select)
        {
            Arrange();
            FillHoles(now); // of the tiles that were ready but not shown until now
        }

        StartJobs(now);
        _complete = !_selectNext && CheckComplete();
    }

    /// <summary>The land of a column is different now. Only marks the tiles that show it.</summary>
    public void Invalidate(int x, int z)
    {
        for (int level = 0; level <= _topLevel; level++)
        {
            // A tile reads one point beyond its edges, and the points on both edges. A point of smooth land also reads the columns just before it.
            int size = FarTile.SizeOf(level), spacing = size / FarSamples.Quads;
            for (int tz = ToTile((long)z - spacing - 1, size); tz <= ToTile((long)z + spacing + 1, size); tz++)
            {
                for (int tx = ToTile((long)x - spacing - 1, size); tx <= ToTile((long)x + spacing + 1, size); tx++)
                {
                    if (_tiles.TryGetValue(Key(level, tx, tz), out FarTile? tile))
                    {
                        tile.Version++;
                        tile.RetryAt = 0;
                        _complete = false;
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (FarJob job in _jobs)
        {
            job.Cancel();
        }

        // The game may close what the field reads.
        long start = Stopwatch.GetTimestamp();
        foreach (FarJob job in _jobs)
        {
            if (job.IsRunning)
            {
                TimeSpan left = TimeSpan.FromSeconds(2) - Stopwatch.GetElapsedTime(start);
                job.Handle?.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
        }

        foreach (FarTile tile in _all)
        {
            tile.Mesh?.Dispose();
        }

        while (_spareMeshes.TryPop(out IFarMesh? mesh))
        {
            mesh.Dispose();
        }

        _tiles.Clear();
        _readyBelow.Clear();
        _all.Clear();
        _wanted.Clear();
        _shown.Clear();
        _spareSamples.Clear();
        MeshBytes = 0;
        _arrangement++;
    }

    private static int ToTile(long column, int size) => (int)FloorDiv(column, size);

    private static long FloorDiv(long a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>26 bits for each coordinate are enough for the smallest tiles.</summary>
    private static long Key(int level, int x, int z) => ((long)level << 52) | ((x & 0x3FFFFFFL) << 26) | (z & 0x3FFFFFFL);

    /// <summary>Gives new samples to their tiles, and frees the jobs that failed or that nobody needs any more.</summary>
    private void CollectJobs(long now)
    {
        foreach (FarJob job in _jobs)
        {
            if (job.IsDone ? job.Tile is not null : job.Handle is not { IsCompleted: true })
            {
                continue;
            }

            if (job.Tile is not { } tile)
            {
                // The tile left its samples to the job. Once it is done they are those of the tile again.
                _spareSamples.Push(job.Samples!);
                job.Free();
                continue;
            }

            bool fresh = job.Samples != tile.Samples;
            if (job.Handle!.Error is { } error)
            {
                Fail(tile, error, now);
                if (fresh)
                {
                    _spareSamples.Push(job.Samples!);
                }

                tile.Job = null;
                job.Free();
                continue;
            }

            if (fresh)
            {
                if (tile.Samples is not null)
                {
                    _spareSamples.Push(tile.Samples);
                }

                (tile.Samples, tile.SampledVersion, tile.Failures) = (job.Samples, job.Version, 0);
            }

            job.IsDone = true;
        }
    }

    private void Fail(FarTile tile, Exception error, long now)
    {
        if (tile.Failures == 0)
        {
            _log.Error($"Far terrain at {(long)tile.X * tile.Size}, {(long)tile.Z * tile.Size} ({tile.Size} m) could not be sampled.", error);
        }

        tile.RetryAt = now + (Stopwatch.Frequency << Math.Min(tile.Failures, 6));
        tile.Failures++;
    }

    /// <summary>
    /// First tiles whose near land goes soon, then new ones in the order of their urgency, then all others in turn, so that constant edits in
    /// one place do not hold up the rest.
    /// </summary>
    private void StartJobs(long now)
    {
        int slot = 0;
        foreach (FarTile tile in _shown)
        {
            if (tile.Recut == CutState.Soon && !TryStart(tile, now, ref slot))
            {
                return;
            }
        }

        foreach (FarTile tile in _wanted)
        {
            if (!tile.Ready && !TryStart(tile, now, ref slot))
            {
                return;
            }
        }

        for (int n = _all.Count; n > 0; n--)
        {
            _nextStart = _nextStart < _all.Count ? _nextStart : 0;
            if (!TryStart(_all[_nextStart], now, ref slot))
            {
                return;
            }

            _nextStart++;
        }
    }

    /// <returns>False if all slots are taken.</returns>
    private bool TryStart(FarTile tile, long now, ref int slot)
    {
        bool wanted = tile.Wanted == _selection;
        if (tile.Job is not null || now < tile.RetryAt)
        {
            return true;
        }

        bool outdated = tile.MeshedVersion != tile.Version && wanted;
        bool recut = tile.Recut != CutState.Current
            && (tile.Recut != CutState.Later || Stopwatch.GetElapsedTime(tile.WrittenAt, now).TotalSeconds >= RecutSeconds);
        if (!outdated && !recut)
        {
            return true;
        }

        while (slot < _jobs.Length && _jobs[slot].Handle is not null)
        {
            slot++;
        }

        if (slot == _jobs.Length)
        {
            return false;
        }

        tile.Job = _jobs[slot];
        FindCut(tile, tile.Job.Cut);
        bool sample = tile.SampledVersion != tile.Version && wanted;
        tile.Job.Start(_scheduler, tile, !sample ? null : _spareSamples.TryPop(out FarSamples? samples) ? samples : new FarSamples());
        return true;
    }

    /// <summary>Uploads finished meshes within the budget, the most urgent first.</summary>
    /// <returns>True if a tile is ready that was not.</returns>
    private bool Upload(long updateStart)
    {
        bool added = false, uploaded = false;
        long before = UploadedBytes;
        while (MostUrgentJob() is { } job)
        {
            FarTile tile = job.Tile!;
            if (!FitsNearLand(tile, job.Cut))
            {
                tile.Job = null; // the land has gone in the meantime, so the mesh would be a hole
                job.Free();
                continue;
            }

            // One upload at least, but it can wait for the next update if this one has done much other work. Another one needs time to spare,
            // because they do not all take the same, and new tiles have to be arranged after it.
            double left = _options.UpdateMs - Stopwatch.GetElapsedTime(updateStart).TotalMilliseconds;
            if ((uploaded ? left < 2 * _uploadMs : !_waited && left < Math.Min(_uploadMs, _options.UpdateMs * 0.75)) || (uploaded && UploadedBytes - before >= _options.UploadBytes))
            {
                _waited = !uploaded;
                return added;
            }

            added |= !tile.Ready;
            long start = Stopwatch.GetTimestamp();
            job.Cut.CopyTo(tile.Cut, 0);
            Show(tile, job.Mesh, job.Version, updateStart);
            CompareCut(tile);
            tile.Job = null;
            job.Free();
            uploaded = true;
            _uploadMs += (Stopwatch.GetElapsedTime(start).TotalMilliseconds - _uploadMs) / 8;
        }

        _waited = false;
        return added;
    }

    private FarJob? MostUrgentJob()
    {
        FarJob? first = null;
        foreach (FarJob job in _jobs)
        {
            if (job is { IsDone: true, Tile: { } tile } && (first is null || Order(tile, first.Tile!) < 0))
            {
                first = job;
            }
        }

        return first;

        static int Order(FarTile a, FarTile b)
        {
            int soon = (b.Recut == CutState.Soon).CompareTo(a.Recut == CutState.Soon), known = a.Ready.CompareTo(b.Ready);
            return soon != 0 ? soon : known != 0 ? known : !a.Ready ? MostUrgentFirst(a, b) : a.WrittenAt.CompareTo(b.WrittenAt);
        }
    }

    private bool FitsNearLand(FarTile tile, uint[] cut)
    {
        for (int v = 0; v < tile.Cells; v++)
        {
            if (!AreShown(tile, v, cut[v]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Not limited by the budget, because the sky would show. Rare: usually the near land says early what it leaves.</summary>
    private void FillHoles(long now)
    {
        foreach (FarTile tile in _shown)
        {
            if (tile.Recut == CutState.Now)
            {
                FindCut(tile, tile.Cut);
                _mesher.Make(tile, tile.Samples!, tile.Cut);
                Show(tile, _mesher, tile.SampledVersion, now);
                tile.Recut = CutState.Current;
                UrgentCount++;
            }
        }
    }

    /// <summary>Puts a mesh into a tile, whose cut has to be set already.</summary>
    private void Show(FarTile tile, FarTileMesher mesh, long version, long now)
    {
        tile.Mesh ??= _spareMeshes.TryPop(out IFarMesh? spare) ? spare : _createMesh();
        int bytes = mesh.Upload(tile);
        MeshBytes += bytes - tile.Bytes;
        UploadedBytes += bytes;
        UploadCount++;
        (tile.Bytes, tile.MeshedVersion, tile.WrittenAt) = (bytes, version, now);
        tile.HasCut = tile.Cut.AsSpan().ContainsAnyExcept(0u);
        if (!tile.Ready)
        {
            tile.Ready = true;
            CountReady(tile, 1);
        }
    }

    private bool CheckComplete()
    {
        foreach (FarJob job in _jobs)
        {
            if (job.Handle is not null)
            {
                return false;
            }
        }

        foreach (FarTile tile in _all)
        {
            if (!tile.Ready || tile.Recut != CutState.Current || tile.MeshedVersion != tile.Version)
            {
                return false;
            }
        }

        return true;
    }
}
