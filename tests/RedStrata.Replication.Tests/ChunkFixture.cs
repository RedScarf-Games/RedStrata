using System;
using RedStrata.Core;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World;
using RedStrata.World.Voxels;
using RedStrata.World.Serialization;

namespace RedStrata.Replication.Tests;

/// <summary>Flat base field: stone below a surface, air above. Mirrors the Simulation test helper.</summary>
internal sealed class ChunkFlatField : IBaseField
{
    private readonly Fixed _surface;
    private readonly MaterialId _stone;

    public ChunkFlatField(Fixed surface, MaterialId stone)
    {
        _surface = surface;
        _stone = stone;
    }

    public GeneratorKey Key => new GeneratorKey("test.chunk.flat", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        sample.Surface = _surface;
        sample.FluidSurface = Fixed.Zero;
        sample.Biome = 0;
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
        y < sample.Surface.CeilCell ? _stone : default;

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
}

/// <summary>Builds voxel worlds for chunk replication tests.</summary>
internal static class ChunkFx
{
    /// <summary>Creates a flat-world voxel world and reports the plank block state used for edits.</summary>
    public static VoxelWorld NewWorld(out BlockStateId plank)
    {
        var registry = new MaterialRegistry();
        var stone = registry.RegisterMaterial("test:chunk_stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        var plankMat = registry.RegisterMaterial("test:chunk_plank", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        registry.RegisterMaterial("test:chunk_sand", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision | MaterialFlags.Layered);
        plank = registry.RegisterBlockState("test:chunk_plank_block", plankMat);
        return new VoxelWorld(WorldLayout.Standard, registry, new ChunkFlatField(new Fixed(10 * 256), stone));
    }

    /// <summary>
    /// Canonical bytes of a chunk as the world currently holds it. Absent or empty chunks map to an empty array,
    /// so a base-only chunk and a never-edited chunk compare equal.
    /// </summary>
    public static byte[] Canonical(VoxelWorld world, ChunkPos pos)
    {
        var set = world.CaptureSnapshots(pos);
        if (!set.TryGet(pos, out var snapshot) || snapshot == null || ChunkSerializer.IsEmpty(snapshot))
            return Array.Empty<byte>();
        var writer = new ByteWriter(256);
        ChunkSerializer.Write(snapshot, writer);
        return writer.ToArray();
    }
}
