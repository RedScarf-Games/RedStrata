using RedStrata.Core.Mathematics;


using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;

namespace RedStrata.World.Voxels;

/// <summary>
/// Collects changed chunks and regions between seals. Simulation thread only.
/// Keys are sorted on seal, so output never depends on hash order.
/// </summary>
public sealed class ChangeJournal
{
    private readonly LongMap<byte> _chunks = new();
    private readonly LongMap<byte> _regions = new();

    /// <summary>Records that the given layers of a chunk changed.</summary>
    public void Mark(ChunkPos chunk, ChunkLayers layers)
    {
        ref byte mask = ref _chunks.GetValueRefOrAddDefault(chunk.Key, out _);
        mask |= (byte)layers;
        ref byte region = ref _regions.GetValueRefOrAddDefault(WorldLayout.RegionOfChunk(chunk).Key, out _);
        region = 1;
    }

    /// <summary>Returns the changes since the previous seal as an immutable set and starts a new one.</summary>
    public ChangeSet Seal()
    {
        long[] chunkKeys = SortedKeys(_chunks);
        var chunks = new ChunkChange[chunkKeys.Length];
        for (int i = 0; i < chunkKeys.Length; i++)
        {
            chunks[i] = new ChunkChange(ChunkPos.FromKey(chunkKeys[i]), (ChunkLayers)_chunks[chunkKeys[i]]);
        }

        long[] regionKeys = SortedKeys(_regions);
        var regions = new RegionPos[regionKeys.Length];
        for (int i = 0; i < regionKeys.Length; i++)
        {
            regions[i] = RegionPos.FromKey(regionKeys[i]);
        }

        _chunks.Clear();
        _regions.Clear();
        return new ChangeSet(chunks, regions);
    }

    private static long[] SortedKeys(LongMap<byte> map)
    {
        var keys = new long[map.Count];
        int i = 0;
        foreach (KeyValuePair<long, byte> entry in map)
        {
            keys[i++] = entry.Key;
        }

        Array.Sort(keys);
        return keys;
    }
}
