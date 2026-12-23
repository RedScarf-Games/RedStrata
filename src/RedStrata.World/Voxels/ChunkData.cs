using System;
using RedStrata.Core.Mathematics;


namespace RedStrata.World.Voxels;

/// <summary>
/// Mutable storage for one chunk. Sections and overlay are allocated on first write.
/// Owned by the simulation thread; read only through <see cref="ChunkSnapshot"/>.
/// </summary>
internal sealed class ChunkData
{
    public readonly ChunkPos Pos;

    /// <summary>Last-change stamp per layer slot (see <see cref="ChunkLayerBits"/>).</summary>
    public readonly ulong[] Stamps = new ulong[4];

    /// <summary>Terrain overlay, allocated on first terrain edit.</summary>
    public ColumnOverlay? Overlay;

    /// <summary>Block sections, indexed by section number bottom to top; null means no blocks.</summary>
    public readonly BlockSection?[] Sections;

    /// <summary>Object occupancy in world coordinates, allocated on first object write.</summary>
    public CellIndex? Objects;

    public ChunkData(ChunkPos pos, int sectionCount)
    {
        Pos = pos;
        Sections = new BlockSection?[sectionCount];
    }
}
