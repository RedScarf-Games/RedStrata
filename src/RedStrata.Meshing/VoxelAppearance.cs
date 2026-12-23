using RedStrata.World.Voxels;

namespace RedStrata.Meshing;

/// <summary>How a cell is drawn.</summary>
public enum VoxelRenderMode : byte
{
    /// <summary>Not drawn and does not hide neighbouring faces (air).</summary>
    Invisible = 0,

    /// <summary>Solid cube; hides the faces of opaque neighbours.</summary>
    Opaque = 1,

    /// <summary>Drawn into the translucent list (fluids); hidden only by an identical neighbour.</summary>
    Translucent = 2,

    /// <summary>Alpha-tested cube (leaves, glass): faces toward every non-opaque neighbour, cutout bit set.</summary>
    Cutout = 3,

    /// <summary>Two crossed diagonal planes (plants), alpha-tested.</summary>
    Cross = 4,

    /// <summary>
    /// Land that an <see cref="ISurfaceMesher"/> draws instead of the cube mesher, up to its <see cref="CellInfo.Fill"/>. A full
    /// cell hides the faces of its neighbours like <see cref="Opaque"/>, unless it is smooth land with nothing on it; one with a fill hides none. Use it for every
    /// <see cref="RedStrata.World.MaterialFlags.Layered"/> material.
    /// </summary>
    Surface = 5,
}

/// <summary>Texture layers and mode of one cell, as resolved by the game.</summary>
/// <param name="Mode">Render mode.</param>
/// <param name="TopLayer">Texture-array layer of the +Y face.</param>
/// <param name="SideLayer">Layer of the side faces (and of cross planes).</param>
/// <param name="BottomLayer">Layer of the -Y face.</param>
/// <param name="Emissive">Unlit and glowing (vertex bit 7).</param>
/// <param name="Tint">Tint palette index 0..15 (0 = white).</param>
public readonly record struct VoxelAppearance(VoxelRenderMode Mode, ushort TopLayer, ushort SideLayer, ushort BottomLayer, bool Emissive = false, byte Tint = 0)
{
    /// <summary>Air.</summary>
    public static VoxelAppearance Invisible => default;
}

/// <summary>Resolves the appearance of a cell. Must be pure and thread-safe; called many times per section.</summary>
/// <param name="cell">The resolved cell: placed block first, then fluid, then terrain material.</param>
public delegate VoxelAppearance AppearanceResolver(in CellInfo cell);
