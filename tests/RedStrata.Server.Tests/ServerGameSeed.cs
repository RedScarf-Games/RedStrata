using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.World;

namespace RedStrata.Server.Tests;

/// <summary>Pre-server world seeding helpers for ServerGame tests.</summary>
internal static partial class ServerGameRig
{
    /// <summary>Writes a stone block into the saved world at root before any server starts.</summary>
    public static void SeedBlock(string root, Int3 cell)
    {
        var mats = CreateMaterials(out BlockStateId stone);
        using var hw = new HostedWorld(HostedOptions(root, CreateCodecs(), mats));
        hw.Voxels.SetBlock(cell, stone);
        hw.SaveAll();
    }

    /// <summary>Writes a stone slab (inclusive bounds) into the saved world at root before any server starts.</summary>
    public static void SeedSlab(string root, int x0, int x1, int y0, int y1, int z0, int z1)
    {
        var mats = CreateMaterials(out BlockStateId stone);
        using var hw = new HostedWorld(HostedOptions(root, CreateCodecs(), mats));
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                for (int z = z0; z <= z1; z++)
                    hw.Voxels.SetBlock(new Int3(x, y, z), stone);
        hw.SaveAll();
    }

    /// <summary>Reopens the saved world at root and returns the block at cell.</summary>
    public static BlockStateId ReadBlock(string root, Int3 cell)
    {
        var mats = CreateMaterials(out _);
        using var hw = new HostedWorld(HostedOptions(root, CreateCodecs(), mats));
        // Reads do not load from storage; the region must be loaded before reading after reopen.
        if (!hw.EnsureLoaded(cell)) return default;
        return hw.Voxels.Cell(cell).Block;
    }
}
