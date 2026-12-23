using System;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>Light resolvers that need nothing but the materials.</summary>
public static class MaterialLight
{
    /// <summary>
    /// Opaque and layered materials block all light and every other cell lets it through; nothing shines. An unknown material id counts as
    /// clear.
    /// </summary>
    public static LightPropsResolver FromFlags(MaterialRegistry materials)
    {
        ArgumentNullException.ThrowIfNull(materials);
        return (in CellInfo cell) => new LightProps(0,
            cell.Material.Value < materials.MaterialCount
                && (materials.IsOpaque(cell.Material) || materials.IsLayered(cell.Material)) ? (byte)15 : (byte)0);
    }
}
