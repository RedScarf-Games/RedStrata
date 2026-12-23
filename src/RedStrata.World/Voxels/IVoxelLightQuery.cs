using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>Read access to per-cell light for meshing.</summary>
public interface IVoxelLightQuery
{
    /// <summary>Light at a cell: sky light in the low nibble, block light in the high nibble (sky | block &lt;&lt; 4). Above the world top returns 0x0F, below the bottom 0.</summary>
    byte LightAt(Int3 cell);
}
