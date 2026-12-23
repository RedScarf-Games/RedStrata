using System;
using System.IO;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Hosting;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Generation.Reference;
using RedStrata.Server.Config;

namespace RedStrata.Server.BuiltIn;

/// <summary>Built-in defaults used by the dedicated server when no game content is configured.</summary>
public static class SandboxDefaults
{
    /// <summary>Generator key accepted by <see cref="ServerConfig.Generator"/> for the reference hills generator.</summary>
    public const string HillsGeneratorKey = "redstrata:hills";

    /// <summary>
    /// Builds the hosted world options from configuration. Throws <see cref="NotSupportedException"/>
    /// for an unknown generator key and <see cref="ArgumentException"/> for a blank world directory.
    /// </summary>
    public static HostedWorldOptions CreateHostedWorld(ServerConfig config, string baseDir, IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrEmpty(baseDir);
        ArgumentNullException.ThrowIfNull(fs);
        if (string.IsNullOrWhiteSpace(config.WorldDir))
        {
            throw new ArgumentException("WorldDir must not be blank.", nameof(config));
        }

        IWorldGenerator generator = config.Generator switch
        {
            HillsGeneratorKey => new HillsGenerator(),
            _ => throw new NotSupportedException($"Unknown generator '{config.Generator}'."),
        };

        return new HostedWorldOptions(
            Root: Path.Combine(baseDir, config.WorldDir),
            Generator: generator,
            Seed: config.Seed,
            Layout: WorldLayout.Standard,
            Materials: CreateMaterials())
        {
            FileSystem = fs,
            RegionOf = RegionOfEntity,
        };
    }

    /// <summary>
    /// Maps an entity to the region containing its <see cref="Double3"/> position component
    /// (region origin for entities without a position).
    /// </summary>
    private static RegionPos RegionOfEntity(EntityWorld entities, Entity entity)
    {
        if (!entities.TryGet<Double3>(entity, out Double3 p))
        {
            return default;
        }
        int x = (int)Math.Floor(p.X);
        int z = (int)Math.Floor(p.Z);
        return WorldLayout.RegionOfCell(x, z);
    }

    /// <summary>Creates a material registry pre-seeded with the reference material keys.</summary>
    public static MaterialRegistry CreateMaterials()
    {
        var registry = new MaterialRegistry();
        const MaterialFlags solid = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
        registry.RegisterMaterial("stone", solid);
        registry.RegisterMaterial("dirt", solid);
        registry.RegisterMaterial("grass", solid);
        registry.RegisterMaterial("sand", solid);
        registry.RegisterMaterial("ore", solid);
        registry.RegisterMaterial("water", MaterialFlags.Fluid);
        return registry;
    }

    /// <summary>
    /// Content hash advertised to clients. Zero until content packs are loaded; with no packs
    /// configured the sandbox always advertises zero.
    /// </summary>
    public static ulong ContentHash(ServerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return 0;
    }
}
