using System;
using Delve.Game.Generation;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Generation;

namespace Delve.Game;

/// <summary>Strata Delve world generator: rolling hills over layered rock with rare ember ore.</summary>
public sealed class DelveGenerator : IWorldGenerator
{
    /// <summary>Stable generator key.</summary>
    public const string KeyName = "delve:strata";
    /// <summary>Generator version; bump when output changes.</summary>
    public const int Version = 2;

    /// <inheritdoc />
    public GeneratorKey Key => new(KeyName, Version);

    /// <inheritdoc />
    public void Build(GenerationGraph g)
    {
        ArgumentNullException.ThrowIfNull(g);
        var materials = new DelveMaterials(g.Materials);
        g.AddColumn(new DelveHillsStage(g.Seed))
         .AddColumn(new DelveFeatureColumnStage(g.Seed))
         .AddMaterial(new DelveStrataStage(g.Seed, materials));
    }

    /// <summary>Position of the single Ember Heart block of the world with this seed.</summary>
    public static Int3 EmberHeartPosition(ulong seed) => DelveFeatures.EmberHeartPosition(seed);
}
