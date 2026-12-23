using System;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Physics;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Serialization;
using Sandbox.Game;

namespace Sandbox.Tests;

/// <summary>Shared fixtures for Sandbox scenarios: codecs, materials, world seeding.</summary>
public static class SandboxRig
{
    /// <summary>World seed used by every scenario.</summary>
    public const ulong Seed = 4242UL;

    /// <summary>Spawn point (feet) of players, above the seeded floor.</summary>
    public static readonly Double3 Spawn = new(8.5, 10.0, 8.5);

    /// <summary>Builds a frozen codec registry containing the Sandbox components.</summary>
    public static ComponentCodecRegistry CreateCodecs()
    {
        var codecs = new ComponentCodecRegistry();
        Walker.Register(codecs);
        codecs.Freeze();
        return codecs;
    }

    /// <summary>Builds frozen materials and returns the stone block state.</summary>
    public static MaterialRegistry CreateMaterials(out BlockStateId stone, out MaterialId stoneMaterial)
    {
        var materials = new MaterialRegistry();
        stoneMaterial = materials.RegisterMaterial("sandbox:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        stone = materials.RegisterBlockState("sandbox:stone", stoneMaterial);
        materials.Freeze();
        return materials;
    }

    /// <summary>Creates a fresh unique world root directory.</summary>
    public static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "rs-sandbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Hosted world options for the sandbox with an empty generator.</summary>
    public static HostedWorldOptions HostedOptions(string root, ComponentCodecRegistry codecs, MaterialRegistry materials) =>
        new(root, new SandboxEmptyGenerator(), Seed, WorldLayout.Standard, materials)
        {
            Codecs = codecs,
            RegionOf = (w, e) => new RegionPos(0, 0),
        };

    /// <summary>
    /// Seeds a stone floor covering x 0..31, z 0..47 with top surface at y = 9.0.
    /// Opens and closes its own HostedWorld so the server can load it afterwards.
    /// </summary>
    public static void SeedFloor(string root, MaterialRegistry materials, BlockStateId stone)
    {
        using var hw = new HostedWorld(HostedOptions(root, CreateCodecs(), materials));
        for (int x = 0; x < 32; x++)
        for (int z = 0; z < 48; z++)
        for (int y = 6; y <= 8; y++)
            hw.Voxels.SetBlock(new Int3(x, y, z), stone);
        hw.SaveAll();
    }
}

/// <summary>Generator producing only air; the floor is seeded explicitly.</summary>
public sealed class SandboxEmptyGenerator : IWorldGenerator
{
    /// <inheritdoc />
    public GeneratorKey Key => new("sandbox.empty", 1);

    /// <inheritdoc />
    public void Build(GenerationGraph g) => g.AddMaterial(new SandboxAirStage());
}

/// <summary>Material stage that yields air everywhere.</summary>
public sealed class SandboxAirStage : IMaterialStage
{
    /// <inheritdoc />
    public string Name => "sandbox.air";

    /// <inheritdoc />
    public int Radius => 0;

    /// <inheritdoc />
    public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
    {
        material = MaterialId.Air;
        return false;
    }
}

/// <summary>A world without fluids.</summary>
public sealed class NoFluid : IFluidSource
{
    /// <summary>The only one.</summary>
    public static readonly NoFluid Instance = new();

    /// <inheritdoc />
    public bool Sample(Double3 point, out FluidSample sample)
    {
        sample = default;
        return false;
    }
}
