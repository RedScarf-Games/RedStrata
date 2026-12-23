using System;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;

namespace RedStrata.View;

/// <summary>Where the quads of a tile go. The tests have one without GL.</summary>
internal interface IFarMesh : IDisposable
{
    /// <summary>See <see cref="Render.GL.GpuSurfaceMesh.SetData"/>.</summary>
    void SetData(Double3 origin, double scale, ReadOnlySpan<byte> vertices);
}

/// <summary>One square of far terrain, <see cref="Size"/> m wide. Main thread only.</summary>
internal sealed class FarTile(int level, int x, int z)
{
    /// <summary>Chunk cells along each side of a <see cref="Cut"/>, at most.</summary>
    public const int MaxCells = FarSamples.Quads;

    public readonly int Level = level, X = x, Z = z;

    /// <summary>Selection that wants the tile, and arrangement that shows it.</summary>
    public long Wanted, Drawn;

    /// <summary>Position in the list of all tiles.</summary>
    public int Index;

    /// <summary>Squared distance to the focus, for the order of the work.</summary>
    public double Distance;

    /// <summary>Nothing else covers the place, so this tile comes before those that only make the land finer.</summary>
    public bool Missing;

    /// <summary>Changes with <see cref="FarTerrain.Invalidate"/>. The samples and the mesh are current if they have the same version.</summary>
    public long Version = 1, SampledVersion, MeshedVersion;
    public FarSamples? Samples;
    public FarJob? Job;
    public int Failures;
    public long RetryAt;

    /// <summary>The mesh, filled once <see cref="Ready"/>.</summary>
    public IFarMesh? Mesh;
    public bool Ready;
    public int Bytes;

    /// <summary>The mesh was made for a different near land than there is now.</summary>
    public CutState Recut;
    public long WrittenAt;

    /// <summary>One bit per cell that the near land covers, x + 32 * z. A cell is a chunk, or a quad if that is larger.</summary>
    public readonly uint[] Cut = new uint[MaxCells];
    public bool HasCut;

    public int Size => SizeOf(Level);

    public int Spacing => SizeOf(Level) / FarSamples.Quads;

    /// <summary>Cells of the cut along each side.</summary>
    public int Cells => Math.Min(MaxCells, Size / 16);

    /// <summary>Metres along each side.</summary>
    public static int SizeOf(int level) => 64 << level;
}

internal enum CutState : byte
{
    Current,

    /// <summary>Two lands are in one place, which only matters where the near one was changed.</summary>
    Later,

    /// <summary>The near land will leave a place soon.</summary>
    Soon,

    /// <summary>There is a hole.</summary>
    Now,
}

/// <summary>
/// A worker that samples a tile and makes its mesh, or makes the mesh again from the old samples. All members except the work itself belong to
/// the main thread, which uploads the mesh and frees the job.
/// </summary>
internal sealed class FarJob
{
    private static readonly Action<object?> Run = static state => ((FarJob)state!).Work();

    private readonly FarSource _source;
    private readonly FarTileMesher _mesher;
    private readonly Func<bool> _isCancelled;
    private volatile bool _cancelled;
    private int _running;
    private FarTile _shape = null!; // only what never changes in it
    private bool _sample;

    public FarJob(FarSource source)
    {
        _source = source;
        _mesher = new FarTileMesher(source.Layout);
        _isCancelled = () => _cancelled;
    }

    /// <summary>Null if the tile is not needed any more.</summary>
    public FarTile? Tile { get; private set; }

    /// <summary>Its own ones, or those of the tile, which stay as they are until the end of the job.</summary>
    public FarSamples? Samples { get; private set; }

    /// <summary>What the mesh leaves out.</summary>
    public uint[] Cut { get; } = new uint[FarTile.MaxCells];

    /// <summary>The result.</summary>
    public FarTileMesher Mesh => _mesher;

    /// <summary>Version of the samples.</summary>
    public long Version { get; private set; }

    /// <summary>The samples are with the tile, and the mesh waits for its upload.</summary>
    public bool IsDone { get; set; }

    /// <summary>Null when the slot is free.</summary>
    public JobHandle? Handle { get; private set; }

    /// <summary>After <see cref="Cancel"/>: false if the worker does not touch the field any more, even if the job is still queued.</summary>
    public bool IsRunning
    {
        get
        {
            Interlocked.MemoryBarrier(); // the worker says that it runs and then looks for the cancellation, this is the other way round
            return Volatile.Read(ref _running) != 0;
        }
    }

    /// <summary>Set <see cref="Cut"/> first.</summary>
    /// <param name="jobs">Workers.</param>
    /// <param name="tile">The tile.</param>
    /// <param name="fresh">For new samples; null to use those of the tile.</param>
    public void Start(JobScheduler jobs, FarTile tile, FarSamples? fresh)
    {
        (Tile, _shape, _sample, IsDone) = (tile, tile, fresh is not null, false);
        (Samples, Version) = fresh is null ? (tile.Samples, tile.SampledVersion) : (fresh, tile.Version);
        _cancelled = false;
        Handle = jobs.Schedule(Run, this, JobPriority.Low);
    }

    /// <summary>Nobody waits for the result any more.</summary>
    public void Cancel()
    {
        _cancelled = true;
        Tile = null;
    }

    public void Free() => (Tile, Samples, Handle, IsDone) = (null, null, null, false);

    private void Work()
    {
        Interlocked.Exchange(ref _running, 1);
        try
        {
            if (_sample && !_cancelled)
            {
                Samples!.Fill(_source, (long)_shape.X * _shape.Size, (long)_shape.Z * _shape.Size, _shape.Spacing, _isCancelled);
            }

            if (!_cancelled)
            {
                _mesher.Make(_shape, Samples!, Cut);
            }
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }
}
