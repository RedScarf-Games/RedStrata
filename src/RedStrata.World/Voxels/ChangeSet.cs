using RedStrata.Core.Mathematics;


using System;
using System.Numerics;

namespace RedStrata.World.Voxels;

/// <summary>Mutable layers of a chunk. Values are single bits so they can be combined as flags.</summary>
[Flags]
public enum ChunkLayers : byte
{
    /// <summary>No layers.</summary>
    None = 0,
    /// <summary>Column overlay spans.</summary>
    Terrain = 1,
    /// <summary>Block sections.</summary>
    Blocks = 2,
    /// <summary>Fluid in terrain spans.</summary>
    Fluid = 4,
    /// <summary>Object occupancy.</summary>
    Objects = 8,
}

/// <summary>A chunk that changed during a tick, with the layers that changed.</summary>
public readonly record struct ChunkChange(ChunkPos Chunk, ChunkLayers Layers);

/// <summary>Immutable result of <see cref="ChangeJournal.Seal"/>. Chunks and regions are sorted by key.</summary>
public sealed class ChangeSet
{
    /// <summary>A set with no changes.</summary>
    public static readonly ChangeSet Empty = new(Array.Empty<ChunkChange>(), Array.Empty<RegionPos>());

    private readonly ChunkChange[] _chunks;
    private readonly RegionPos[] _regions;

    internal ChangeSet(ChunkChange[] chunks, RegionPos[] regions)
    {
        _chunks = chunks;
        _regions = regions;
    }

    /// <summary>Changed chunks in ascending key order.</summary>
    public ReadOnlySpan<ChunkChange> Chunks => _chunks;

    /// <summary>Regions containing a changed chunk, in ascending key order.</summary>
    public ReadOnlySpan<RegionPos> DirtyRegions => _regions;

    /// <summary>True when nothing changed.</summary>
    public bool IsEmpty => _chunks.Length == 0;
}

/// <summary>Maps single-bit layers to stamp slots.</summary>
internal static class ChunkLayerBits
{
    /// <summary>Stamp slot (0..3) for a single layer bit.</summary>
    public static int IndexOf(ChunkLayers layer) => BitOperations.TrailingZeroCount((uint)layer);
}
