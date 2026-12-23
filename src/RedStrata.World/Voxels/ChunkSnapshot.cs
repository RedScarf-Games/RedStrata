using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

using System;
using System.Collections.Generic;

namespace RedStrata.World.Voxels;

/// <summary>
/// Immutable copy of one chunk's terrain and block layers and stamps. Safe to read from any thread.
/// Object occupancy is copied as world cells with entity ids.
/// </summary>
public sealed class ChunkSnapshot
{
    private readonly ChunkPos _pos;
    private readonly int _minY;
    private readonly ulong[] _stamps;
    private readonly ushort[]?[] _blocks;
    private readonly ulong[]?[] _columns;
    private readonly byte[]?[]? _fills;
    private readonly (Int3 Cell, int Entity)[] _objects;

    private ChunkSnapshot(ChunkPos pos, int minY, ulong[] stamps, ushort[]?[] blocks, ulong[]?[] columns,
        byte[]?[]? fills, (Int3 Cell, int Entity)[] objects)
    {
        _pos = pos;
        _minY = minY;
        _stamps = stamps;
        _blocks = blocks;
        _columns = columns;
        _fills = fills;
        _objects = objects;
    }

    /// <summary>Number of block sections in this chunk.</summary>
    internal int SectionCount => _blocks.Length;

    /// <summary>Number of the lowest section: its Y divided by 16.</summary>
    internal int LowestSection => _minY / WorldLayout.SectionHeight;

    /// <summary>Raw block ids of section <paramref name="section"/> in BlockSection index order, or empty when absent.</summary>
    internal ReadOnlySpan<ushort> RawSection(int section) =>
        _blocks[section] is { } data ? data : ReadOnlySpan<ushort>.Empty;

    /// <summary>Object cells with their entity ids, in world coordinates.</summary>
    internal ReadOnlySpan<(Int3 Cell, int Entity)> Objects => _objects;

    /// <summary>Chunk this snapshot was taken from.</summary>
    public ChunkPos Pos => _pos;

    /// <summary>Stamp of the last change to a layer when the snapshot was taken (0 when never changed).</summary>
    public ulong Stamp(ChunkLayers layer) => _stamps[ChunkLayerBits.IndexOf(layer)];

    /// <summary>True when the column had an overlay record.</summary>
    public bool HasOverlay(int column) => _columns[column] != null;

    /// <summary>Raw span encodings of a column; empty when the column has no overlay record.</summary>
    public ReadOnlySpan<ulong> Spans(int column)
    {
        ulong[]? spans = _columns[column];
        return spans is null ? default : new ReadOnlySpan<ulong>(spans);
    }

    /// <summary>True when a top cell of the overlay is partly filled.</summary>
    public bool HasFills => _fills is not null;

    /// <summary><see cref="TerrainSpan.Fill"/> of each span of a column; empty while <see cref="HasFills"/> is false.</summary>
    public ReadOnlySpan<byte> Fills(int column) => _fills is null ? default : _fills[column];

    /// <summary>Block state at a chunk-local column and world Y.</summary>
    public BlockStateId BlockAt(int localX, int y, int localZ)
    {
        ushort[]? data = _blocks[(y - _minY) >> 4];
        if (data == null)
        {
            return default;
        }

        return new BlockStateId(data[BlockSection.IndexOf(localX, y & 15, localZ)]);
    }

    internal static ChunkSnapshot Capture(ChunkData chunk, WorldLayout layout)
    {
        var stamps = (ulong[])chunk.Stamps.Clone();

        var blocks = new ushort[]?[chunk.Sections.Length];
        for (int s = 0; s < blocks.Length; s++)
        {
            BlockSection? section = chunk.Sections[s];
            if (section == null)
            {
                continue;
            }

            var data = new ushort[BlockSection.Volume];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = section.Get(i).Value;
            }

            blocks[s] = data;
        }

        var columns = new ulong[]?[ColumnOverlay.Columns];
        byte[]?[]? fills = null;
        if (chunk.Overlay != null)
        {
            if (chunk.Overlay.HasFills) fills = new byte[]?[columns.Length];
            for (int c = 0; c < columns.Length; c++)
            {
                if (chunk.Overlay.HasRecord(c))
                {
                    columns[c] = chunk.Overlay.GetSpans(c).ToArray();
                    if (fills != null) fills[c] = chunk.Overlay.GetFills(c).ToArray();
                }
            }
        }

        List<(Int3 Cell, int Entity)> objects = new();
        chunk.Objects?.CopyEntries(objects);

        return new ChunkSnapshot(chunk.Pos, layout.MinY, stamps, blocks, columns, fills, objects.ToArray());
    }
}

/// <summary>Immutable set of chunk snapshots keyed by chunk position.</summary>
public sealed class SnapshotSet
{
    private readonly LongMap<ChunkSnapshot> _map;

    internal SnapshotSet(LongMap<ChunkSnapshot> map)
    {
        _map = map;
    }

    /// <summary>Number of snapshotted chunks.</summary>
    public int Count => _map.Count;

    /// <summary>Looks up a chunk's snapshot.</summary>
    public bool TryGet(ChunkPos pos, out ChunkSnapshot? snapshot)
    {
        if (_map.TryGetValue(pos.Key, out ChunkSnapshot value))
        {
            snapshot = value;
            return true;
        }

        snapshot = null;
        return false;
    }
}
