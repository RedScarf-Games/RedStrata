using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>
/// A second fluid rule, unlike the one of the engine: each column holds a volume of water, in 1/256 of a cell, that lies on its
/// highest solid cell and flows to the lower neighbour. No water is made or lost. The voxel world does not hear of it.
/// </summary>
internal sealed class VolumeWater : IFluidRule, IRegionData
{
    private const int Side = WorldLayout.ChunkSize;
    private const int MaxVolume = 1 << 20;

    private sealed class Chunk
    {
        public readonly int[] Volume = new int[Side * Side];

        /// <summary>Lowest cell of each column that water can fill.</summary>
        public readonly int[] Bed = new int[Side * Side];

        /// <summary>What <see cref="Levels"/> shows of each column.</summary>
        public readonly (int Bed, int Volume)[] Shown = new (int, int)[Side * Side];
    }

    private readonly Dictionary<ChunkPos, Chunk> _chunks = new();
    private readonly HashSet<RegionPos> _loaded = new();
    private readonly HashSet<ChunkPos> _awake = new();
    private readonly HashSet<Int3> _dug = new();
    private FluidContext? _context;
    private MaterialId _water;

    public FluidLevelMap Levels { get; } = new();

    /// <summary>Volume in the regions in memory.</summary>
    public long Total => _chunks.Values.Sum(c => c.Volume.Sum(v => (long)v));

    public int AwakeChunks => _awake.Count;

    /// <summary>For <see cref="HostedWorldOptions.FluidRule"/>.</summary>
    public IFluidRule Start(FluidContext context)
    {
        _context = context;
        _water = FormatWorld.Material(context.Voxels.Materials, "fix:water");
        return this;
    }

    public int VolumeAt(int x, int z) =>
        _chunks.TryGetValue(WorldLayout.ChunkOf(x, z), out Chunk? chunk) ? chunk.Volume[Index(x, z)] : 0;

    /// <summary>Pours water into a column of a loaded region.</summary>
    public void Pour(int x, int z, int volume)
    {
        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        if (!_loaded.Contains(WorldLayout.RegionOfChunk(pos))) throw new InvalidOperationException("not loaded");
        Get(pos).Volume[Index(x, z)] += volume;
        _awake.Add(pos);
        Show(pos);
    }

    public void CellsEdited(Int3 bottom, int count)
    {
        if (_loaded.Contains(WorldLayout.RegionOfCell(bottom.X, bottom.Z))) _dug.Add(new Int3(bottom.X, 0, bottom.Z));
    }

    public void RegionLoaded(RegionPos region, IReadOnlyList<StoredFluid> stored)
    {
        _loaded.Add(region);
        foreach (ChunkPos pos in Of(region))
        {
            FindBeds(pos, _chunks[pos]);
            Show(pos, tell: false);
            _awake.Add(pos);
        }
    }

    public void RegionStarted(RegionPos region)
    {
        // Water that stood at the border, on either side. This rule looks at whole chunks.
        foreach (ChunkPos pos in _chunks.Keys)
        {
            RegionPos own = WorldLayout.RegionOfChunk(pos);
            if (Math.Abs(own.X - region.X) + Math.Abs(own.Z - region.Z) <= 1) _awake.Add(pos);
        }
    }

    public void RegionUnloaded(RegionPos region)
    {
        _loaded.Remove(region);
        foreach (ChunkPos pos in Of(region))
        {
            _chunks.Remove(pos);
            _awake.Remove(pos);
        }

        _dug.RemoveWhere(c => WorldLayout.RegionOfCell(c.X, c.Z) == region);
        Levels.RemoveRegion(region);
    }

    public void Tick(ulong tick, int budget)
    {
        foreach (Int3 column in _dug)
        {
            ChunkPos pos = WorldLayout.ChunkOf(column.X, column.Z);
            if (_chunks.TryGetValue(pos, out Chunk? chunk)) chunk.Bed[Index(column.X, column.Z)] = FindBed(column.X, column.Z);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++) _awake.Add(WorldLayout.ChunkOf(column.X + dx, column.Z + dz));
            }
        }

        _dug.Clear();
        var changed = new HashSet<ChunkPos>();
        var visited = new List<ChunkPos>();
        foreach (ChunkPos pos in _awake.OrderBy(p => p.X).ThenBy(p => p.Z))
        {
            if (!Active(pos)) continue; // it stays awake
            if (budget <= 0) break;
            budget -= Side * Side;
            visited.Add(pos);
            Flow(pos, changed);
        }

        foreach (ChunkPos pos in visited)
        {
            Show(pos);
            _awake.Remove(pos);
        }

        foreach (ChunkPos pos in changed)
        {
            Show(pos);
            _context!.RegionChanged(WorldLayout.RegionOfChunk(pos)); // also when no level shows it
            _awake.UnionWith([pos, new(pos.X - 1, pos.Z), new(pos.X + 1, pos.Z), new(pos.X, pos.Z - 1), new(pos.X, pos.Z + 1)]);
        }
    }

    private bool Active(ChunkPos pos) => _loaded.Contains(WorldLayout.RegionOfChunk(pos)) && _context!.IsActive(pos);

    private void Flow(ChunkPos pos, HashSet<ChunkPos> changed)
    {
        for (int i = 0; i < Side * Side; i++)
        {
            int x = (pos.X * Side) + (i % Side);
            int z = (pos.Z * Side) + (i / Side);
            Exchange(x, z, x + 1, z, changed);
            Exchange(x, z, x, z + 1, changed);
            if (i % Side == 0) Exchange(x, z, x - 1, z, changed);
            if (i / Side == 0) Exchange(x, z, x, z - 1, changed);
        }
    }

    private void Exchange(int x, int z, int toX, int toZ, HashSet<ChunkPos> changed)
    {
        ChunkPos posA = WorldLayout.ChunkOf(x, z), posB = WorldLayout.ChunkOf(toX, toZ);
        if (posA != posB && !Active(posB)) return;
        int a = Index(x, z), b = Index(toX, toZ);
        if (VolumeAt(x, z) == 0 && VolumeAt(toX, toZ) == 0) return;
        Chunk from = Get(posA), to = Get(posB);
        int flow = ((from.Bed[a] * 256) + from.Volume[a] - (to.Bed[b] * 256) - to.Volume[b]) / 4;
        flow = Math.Clamp(flow, -to.Volume[b], from.Volume[a]);
        if (flow == 0) return;
        from.Volume[a] -= flow;
        to.Volume[b] += flow;
        changed.Add(posA);
        changed.Add(posB);
    }

    private Chunk Get(ChunkPos pos)
    {
        if (_chunks.TryGetValue(pos, out Chunk? chunk)) return chunk;
        _chunks.Add(pos, chunk = new Chunk());
        FindBeds(pos, chunk);
        return chunk;
    }

    private void FindBeds(ChunkPos pos, Chunk chunk)
    {
        for (int i = 0; i < Side * Side; i++) chunk.Bed[i] = FindBed((pos.X * Side) + (i % Side), (pos.Z * Side) + (i / Side));
    }

    private int FindBed(int x, int z)
    {
        VoxelWorld world = _context!.Voxels;
        int y = world.Layout.MaxY;
        while (y > world.Layout.MinY && !world.Solid(new Int3(x, y - 1, z))) y--;
        return y;
    }

    /// <summary>Brings <see cref="Levels"/> up to date with the volumes of a chunk.</summary>
    private void Show(ChunkPos pos, bool tell = true)
    {
        if (!_chunks.TryGetValue(pos, out Chunk? chunk)) return;
        for (int i = 0; i < Side * Side; i++)
        {
            (int Bed, int Volume) old = chunk.Shown[i], now = (chunk.Bed[i], chunk.Volume[i]);
            if (old == now) continue;
            chunk.Shown[i] = now;
            int top = Math.Max(old.Bed + ((old.Volume + 255) / 256), now.Bed + ((now.Volume + 255) / 256));
            for (int y = Math.Min(old.Bed, now.Bed); y < top; y++)
            {
                int before = Level(old, y), level = Level(now, y);
                if (before == level) continue;
                var cell = new Int3((pos.X * Side) + (i % Side), y, (pos.Z * Side) + (i / Side));
                if (level == 0) Levels.Remove(FluidCells.Key(cell));
                else Levels.Set(FluidCells.Key(cell), new FluidEntry(_water, level));
                if (tell) _context!.LevelChanged(cell);
            }
        }

        static int Level((int Bed, int Volume) column, int y) =>
            y < column.Bed ? 0 : Math.Clamp((column.Volume - ((y - column.Bed) * 256) + 31) / 32, 0, FluidLevelMap.SourceLevel);
    }

    private List<ChunkPos> Of(RegionPos region) =>
        _chunks.Keys.Where(p => WorldLayout.RegionOfChunk(p) == region).OrderBy(p => p.X).ThenBy(p => p.Z).ToList();

    private static int Index(int x, int z) => ((z & (Side - 1)) * Side) + (x & (Side - 1));

    public string Key => "fix:volumes";
    public ushort Version => 1;
    public int MaxBytes => 1 << 20;

    /// <summary>u8 chunks, then for each i32 x, i32 z and 256 varu32 volumes.</summary>
    public bool Write(RegionPos region, ByteWriter output)
    {
        List<ChunkPos> wet = Of(region).Where(p => _chunks[p].Volume.Any(v => v != 0)).ToList();
        if (wet.Count == 0) return false;
        output.WriteU8((byte)wet.Count);
        foreach (ChunkPos pos in wet)
        {
            output.WriteI32(pos.X);
            output.WriteI32(pos.Z);
            foreach (int volume in _chunks[pos].Volume) output.WriteVarU32((uint)volume);
        }

        return true;
    }

    public void Read(RegionPos region, ushort version, ReadOnlySpan<byte> data)
    {
        var r = new ByteReader(data);
        int count = r.ReadU8();
        for (int c = 0; c < count; c++)
        {
            var pos = new ChunkPos(r.ReadI32(), r.ReadI32());
            var chunk = new Chunk();
            if (WorldLayout.RegionOfChunk(pos) != region || !_chunks.TryAdd(pos, chunk)) throw new WireFormatException("chunk of the volumes");
            for (int i = 0; i < chunk.Volume.Length; i++)
            {
                uint volume = r.ReadVarU32();
                if (volume > MaxVolume) throw new WireFormatException("volume");
                chunk.Volume[i] = (int)volume;
            }
        }

        r.ExpectEnd();
    }
}
