using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Hosting;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>Where water comes from and where it goes. The numbers are in saved worlds.</summary>
public enum Source
{
    None = 0,

    /// <summary>Gives <see cref="Water.SpringRate"/> each step until there is a metre of water over it.</summary>
    Spring = 1,

    /// <summary>Takes all water that reaches its column.</summary>
    Drain = 2,
}

/// <summary>
/// The water: a volume on each column of land, which flows to lower neighbours. Only springs and drains make and take water. It replaces the
/// fluid rule of the engine, and it is saved with the region that it is in.
/// </summary>
/// <remarks>
/// Heights and volumes are whole numbers, 65536 for a metre on a column of 1 x 1 m, so no water is lost in rounding. A step goes over the pairs of
/// neighbours four times: along X from even columns, along X from odd ones, and the same along Z. No column is in two pairs of one pass, so the
/// order of the work does not matter, and the same land gives the same water. Chunks where nothing moves sleep.
/// </remarks>
public sealed class Water : IFluidRule, IRegionData
{
    /// <summary>Columns along a side of a chunk.</summary>
    public const int Side = WorldLayout.ChunkSize;

    /// <summary>Units of height and volume for a metre.</summary>
    public const int Metre = 65536;

    /// <summary>Water of this depth is seen and is in the way of buildings. Less only wets the ground.</summary>
    public const int Visible = Metre / 32;

    /// <summary>What a spring gives in one step.</summary>
    public const int SpringRate = Metre / 8;

    /// <summary>Most chunks in one step, so that a flood slows down and not the game. The others go on in the next steps.</summary>
    public const int MaxChunksPerStep = 64;

    /// <summary>Neighbours whose heights differ by less stay as they are, so that a lake comes to rest.</summary>
    private const int Still = Metre / 2048;

    /// <summary>Dry land takes no smaller amount, or a puddle would spread for ever.</summary>
    private const int Film = Metre / 128;

    private const int Columns = WorldLayout.ChunkColumns, RegionSide = WorldLayout.RegionChunks;
    private const uint MaxVolume = 128 * Metre;

    private sealed class Chunk(ChunkPos pos)
    {
        public readonly ChunkPos Pos = pos;
        public readonly int[] Ground = new int[Columns], Volume = new int[Columns];
        public readonly Source[] Sources = new Source[Columns];
        public int Version = 1;
        public bool Awake, Moved;
    }

    private readonly Dictionary<ChunkPos, Chunk> _chunks = [];
    private readonly Queue<Chunk> _awake = [];
    private readonly List<Chunk> _working = [], _moved = [];
    private readonly List<(int X, int Z)> _edited = [];
    private FluidContext _world = null!;

    /// <summary>All that springs gave and drains took since the world was opened.</summary>
    public long Given { get; private set; }

    /// <inheritdoc cref="Given"/>
    public long Taken { get; private set; }

    /// <summary>Chunks that wait for the next step.</summary>
    public int AwakeChunks => _awake.Count;

    /// <summary>Empty: bodies would float in it, and this game has none. The game draws the water itself, see <see cref="WaterLook"/>.</summary>
    public FluidLevelMap Levels { get; } = new();

    /// <summary>For the options of the world.</summary>
    internal IFluidRule Start(FluidContext world)
    {
        _world = world;
        return this;
    }

    /// <summary>Depth of the water on a column in <see cref="Metre"/>; 0 where the land is not loaded.</summary>
    public int DepthAt(int x, int z) => _chunks.TryGetValue(WorldLayout.ChunkOf(x, z), out Chunk? chunk) ? chunk.Volume[Index(x, z)] : 0;

    /// <summary>The spring or drain on a column.</summary>
    public Source SourceAt(int x, int z) => _chunks.TryGetValue(WorldLayout.ChunkOf(x, z), out Chunk? chunk) ? chunk.Sources[Index(x, z)] : Source.None;

    /// <summary>Another number after each change of a chunk that can be seen; 0 where no water has been.</summary>
    public int VersionOf(ChunkPos chunk) => _chunks.TryGetValue(chunk, out Chunk? c) ? c.Version : 0;

    /// <summary>Water in the loaded land.</summary>
    public long Total()
    {
        long total = 0;
        foreach (Chunk chunk in _chunks.Values)
        {
            foreach (int volume in chunk.Volume) total += volume;
        }

        return total;
    }

    /// <summary>Puts a spring or a drain on a column of loaded land, or removes it. False if nothing changes.</summary>
    internal bool SetSource(int x, int z, Source source)
    {
        if (SourceAt(x, z) == source) return false;
        ChunkPos pos = WorldLayout.ChunkOf(x, z);
        Chunk chunk = Get(pos);
        chunk.Sources[Index(x, z)] = source;
        chunk.Version++;
        _world.RegionChanged(WorldLayout.RegionOfChunk(pos));
        Wake(pos);
        return true;
    }

    void IFluidRule.Tick(ulong tick, int budget)
    {
        foreach ((int x, int z) in _edited)
        {
            ChunkPos pos = WorldLayout.ChunkOf(x, z);
            Wake(pos);
            if (!_chunks.TryGetValue(pos, out Chunk? chunk)) continue;
            chunk.Ground[Index(x, z)] = GroundAt(x, z);
            chunk.Version++;
        }

        _edited.Clear();
        while (_working.Count < MaxChunksPerStep && _awake.TryDequeue(out Chunk? chunk))
        {
            chunk.Awake = false;
            if (_chunks.GetValueOrDefault(chunk.Pos) == chunk && _world.IsActive(chunk.Pos)) _working.Add(chunk);
        }

        foreach (Chunk chunk in _working) UseSources(chunk);
        for (int pass = 0; pass < 4; pass++)
        {
            foreach (Chunk chunk in _working) Flow(chunk, alongX: pass < 2, first: pass % 2);
        }

        foreach (Chunk chunk in _moved)
        {
            chunk.Moved = false;
            _world.RegionChanged(WorldLayout.RegionOfChunk(chunk.Pos));
            Wake(chunk.Pos);
        }

        _moved.Clear();
        _working.Clear();
    }

    private void UseSources(Chunk chunk)
    {
        for (int i = 0; i < Columns; i++)
        {
            if (chunk.Sources[i] == Source.Spring && chunk.Volume[i] < Metre)
            {
                Change(chunk, i, SpringRate);
                Given += SpringRate;
            }
            else if (chunk.Sources[i] == Source.Drain && chunk.Volume[i] > 0)
            {
                Taken += chunk.Volume[i];
                Change(chunk, i, -chunk.Volume[i]);
            }
        }
    }

    /// <summary>One pass over the pairs of a chunk. The last column of a row has its neighbour in the next chunk.</summary>
    private void Flow(Chunk chunk, bool alongX, int first)
    {
        Chunk? next = null;
        if (first == 1)
        {
            ChunkPos pos = alongX ? new ChunkPos(chunk.Pos.X + 1, chunk.Pos.Z) : new ChunkPos(chunk.Pos.X, chunk.Pos.Z + 1);
            if (_world.IsActive(pos)) next = Get(pos); // Else the water stops there and goes on when the land moves again.
        }

        (int along, int across) = alongX ? (1, Side) : (Side, 1);
        for (int row = 0; row < Side; row++)
        {
            for (int i = first; i < Side; i += 2)
            {
                int at = (row * across) + (i * along);
                if (i + 1 < Side) Level(chunk, at, chunk, at + along);
                else if (next is not null) Level(chunk, at, next, row * across);
            }
        }
    }

    /// <summary>Lets water flow from the higher one of two columns to the lower one.</summary>
    private void Level(Chunk from, int a, Chunk to, int b)
    {
        int fall = from.Ground[a] + from.Volume[a] - to.Ground[b] - to.Volume[b];
        if (fall < 0) (from, a, to, b, fall) = (to, b, from, a, -fall);
        int volume = from.Volume[a];
        if (volume == 0 || fall < Still) return;

        // Not more than a quarter of the water, or a stream would run in lumps.
        int amount = Math.Min(fall / 4, (volume + 3) / 4);
        if (to.Volume[b] == 0 && amount < Film) return;
        Change(from, a, -amount);
        Change(to, b, amount);
    }

    private void Change(Chunk chunk, int column, int by)
    {
        const int seen = Metre / 64;
        int before = chunk.Volume[column];
        chunk.Volume[column] = before + by;
        if (before / seen != (before + by) / seen) chunk.Version++;
        if (chunk.Moved) return;
        chunk.Moved = true;
        _moved.Add(chunk);
    }

    /// <summary>Has a chunk looked at in the next step, and those two whose last columns are paired with its first ones.</summary>
    private void Wake(ChunkPos pos)
    {
        One(pos);
        One(new ChunkPos(pos.X - 1, pos.Z));
        One(new ChunkPos(pos.X, pos.Z - 1));

        void One(ChunkPos at)
        {
            if (!_world.IsActive(at)) return; // RegionStarted wakes it later.
            Chunk chunk = Get(at);
            if (chunk.Awake) return;
            chunk.Awake = true;
            _awake.Enqueue(chunk);
        }
    }

    private Chunk Get(ChunkPos pos)
    {
        if (_chunks.TryGetValue(pos, out Chunk? chunk)) return chunk;
        _chunks.Add(pos, chunk = new Chunk(pos));
        ReadGround(chunk);
        return chunk;
    }

    private void ReadGround(Chunk chunk)
    {
        for (int i = 0; i < Columns; i++) chunk.Ground[i] = GroundAt((chunk.Pos.X * Side) + (i % Side), (chunk.Pos.Z * Side) + (i / Side));
    }

    private int GroundAt(int x, int z)
    {
        Fixed top = _world.Voxels.TryGetSurface(x, z, out Fixed surface, out _) ? surface : Fixed.FromCells(_world.Voxels.Layout.MinY);
        return top.Raw * (Metre / Fixed.UnitsPerMetre);
    }

    private static int Index(int x, int z) => (MathX.FloorMod(z, Side) * Side) + MathX.FloorMod(x, Side);

    // What the world tells about its regions and edits.

    void IFluidRule.CellsEdited(Int3 bottom, int count)
    {
        if (_edited.Count == 0 || _edited[^1] != (bottom.X, bottom.Z)) _edited.Add((bottom.X, bottom.Z));
    }

    /// <summary>The stored water is there already, see <see cref="IRegionData.Read"/>.</summary>
    void IFluidRule.RegionLoaded(RegionPos region, IReadOnlyList<StoredFluid> stored)
    {
        foreach (ChunkPos pos in ChunksOf(region))
        {
            if (_chunks.TryGetValue(pos, out Chunk? chunk)) ReadGround(chunk);
        }
    }

    /// <summary>Wakes the water of a region and the water that stood at its border.</summary>
    void IFluidRule.RegionStarted(RegionPos region)
    {
        foreach (ChunkPos pos in ChunksOf(region, margin: 1))
        {
            if (_chunks.ContainsKey(pos)) Wake(pos);
        }
    }

    void IFluidRule.RegionUnloaded(RegionPos region)
    {
        foreach (ChunkPos pos in ChunksOf(region)) _chunks.Remove(pos);
    }

    void IRegionData.Unload(RegionPos region) => ((IFluidRule)this).RegionUnloaded(region);

    private static IEnumerable<ChunkPos> ChunksOf(RegionPos region, int margin = 0)
    {
        for (int z = -margin; z < RegionSide + margin; z++)
        {
            for (int x = -margin; x < RegionSide + margin; x++) yield return new ChunkPos((region.X * RegionSide) + x, (region.Z * RegionSide) + z);
        }
    }

    // The save: for each chunk with water a byte with its place in the region, and for each column its volume and source in one number.

    string IRegionData.Key => "terraces:water";
    ushort IRegionData.Version => 1;
    int IRegionData.MaxBytes => RegionSide * RegionSide * (1 + (Columns * 5));

    bool IRegionData.Write(RegionPos region, ByteWriter output)
    {
        bool any = false;
        int place = 0;
        foreach (ChunkPos pos in ChunksOf(region))
        {
            if (_chunks.TryGetValue(pos, out Chunk? chunk) && (chunk.Volume.AsSpan().ContainsAnyExcept(0) || chunk.Sources.AsSpan().ContainsAnyExcept(Source.None)))
            {
                any = true;
                output.WriteU8((byte)place);
                for (int i = 0; i < Columns; i++) output.WriteVarU32(((uint)chunk.Volume[i] << 2) | (uint)chunk.Sources[i]);
            }

            place++;
        }

        return any;
    }

    void IRegionData.Read(RegionPos region, ushort version, ReadOnlySpan<byte> data)
    {
        var input = new ByteReader(data);
        while (input.Remaining != 0)
        {
            int place = input.ReadU8();
            var chunk = new Chunk(new ChunkPos((region.X * RegionSide) + (place % RegionSide), (region.Z * RegionSide) + (place / RegionSide)));
            for (int i = 0; i < Columns; i++)
            {
                uint value = input.ReadVarU32();
                if (value >> 2 > MaxVolume || (value & 3) > (uint)Source.Drain) throw new WireFormatException("This is no water.");
                (chunk.Volume[i], chunk.Sources[i]) = ((int)(value >> 2), (Source)(value & 3));
            }

            if (place >= RegionSide * RegionSide || !_chunks.TryAdd(chunk.Pos, chunk)) throw new WireFormatException("This is no chunk of the region.");
        }
    }
}
