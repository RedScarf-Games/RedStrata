using System;
namespace RedStrata.World.Voxels;

/// <summary>
/// Resolved state of one cell after applying the layers in order: objects, blocks, terrain overlay, base field.
/// </summary>
/// <param name="Material">Effective material: the block's material when a block is set, otherwise the terrain material.</param>
/// <param name="Block">Block state, or <see cref="BlockStateId.None"/>.</param>
/// <param name="Fluid">Fluid material from the terrain layer (air when none).</param>
/// <param name="ObjectId">Entity id occupying the cell, or 0.</param>
public readonly record struct CellInfo(MaterialId Material, BlockStateId Block, MaterialId Fluid, int ObjectId)
{
    // Fluid in the low half, fill above it: the cell stays at 12 bytes, and a full one is written with no more stores than before.
    private readonly uint _fluidAndFill = Fluid.Value;

    public MaterialId Material { get; init; } = Material;
    public BlockStateId Block { get; init; } = Block;

    public MaterialId Fluid
    {
        get => new((ushort)_fluidAndFill);
        init => _fluidAndFill = (_fluidAndFill & 0xFFFF_0000) | value.Value;
    }

    /// <summary>
    /// Height of the land in this cell in 1/256 m; 0 means that it is full. Always 0 without <see cref="MaterialFlags.Layered"/>
    /// land and in a cell with a block. An object fills its cell whatever this says.
    /// </summary>
    public byte Fill
    {
        get => (byte)(_fluidAndFill >> 16);
        init => _fluidAndFill = (ushort)_fluidAndFill | ((uint)value << 16);
    }

    public int ObjectId { get; init; } = ObjectId;
}
