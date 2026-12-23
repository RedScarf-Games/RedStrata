using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.World;

namespace RedStrata.World.Generation.Reference;

/// <summary>
/// Reference generator "redstrata:hills" v1: continental height, ridged hills, sea-level water, clipped caves,
/// and a stone/dirt/grass/sand/ore material stage. Pure function of (seed, x, y, z); safe for concurrent reads.
/// Changing any output (including the golden hash in the tests) requires bumping <see cref="Version"/>.
/// </summary>
public sealed class HillsGenerator : IWorldGenerator
{
    public const int Version = 1;

    public GeneratorKey Key => new("redstrata:hills", Version);

    public void Build(GenerationGraph g)
    {
        ArgumentNullException.ThrowIfNull(g);
        var materials = new HillsMaterials(g.Materials);
        g.AddColumn(new ContinentStage(g.Seed))
         .AddColumn(new HillsStage())
         .AddColumn(new CaveStage(g.Seed, g.Layout.MinY))
         .AddFluid(new SeaStage(materials.Water))
         .AddMaterial(new StrataStage(g.Seed, materials));
    }

    /// <summary>Resolved material ids for this generator (looked up, or registered if absent).</summary>
    internal sealed class HillsMaterials
    {
        public HillsMaterials(MaterialRegistry registry)
        {
            Stone = Resolve(registry, "stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
            Dirt = Resolve(registry, "dirt", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
            Grass = Resolve(registry, "grass", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
            Sand = Resolve(registry, "sand", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
            Ore = Resolve(registry, "ore", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
            Water = Resolve(registry, "water", MaterialFlags.Fluid);
        }

        public MaterialId Stone { get; }
        public MaterialId Dirt { get; }
        public MaterialId Grass { get; }
        public MaterialId Sand { get; }
        public MaterialId Ore { get; }
        public MaterialId Water { get; }

        private static MaterialId Resolve(MaterialRegistry registry, string key, MaterialFlags flags)
        {
            if (registry.TryGetMaterial(key, out MaterialId id))
            {
                return id;
            }
            return registry.RegisterMaterial(key, flags);
        }
    }

    /// <summary>Continent height: value noise on a 32-cell lattice, cached, bilinearly interpolated.</summary>
    private sealed class ContinentStage : IColumnStage
    {
        private const int LatticeSpacing = 32;
        private const double Frequency = 0.07;
        private readonly ulong _seed;
        private readonly Func<long, double> _compute;

        public ContinentStage(ulong seed)
        {
            _seed = seed ^ 0xC0A7E17AUL;
            _compute = LatticeValue;
        }

        public string Name => "continent";
        public int Radius => 0;
        public string[] Requires => Array.Empty<string>();

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
        {
            double c = Continent(x, z, context);
            // Ocean where c < 0.4 (surface below sea level 0), land above.
            sample.Surface = Fixed.FromMetres((c - 0.4) * 80.0);
            sample.FluidSurface = Fixed.FromMetres(0.0);
        }

        private double Continent(int x, int z, StageContext context)
        {
            double fx = x / (double)LatticeSpacing;
            double fz = z / (double)LatticeSpacing;
            int ix = (int)Math.Floor(fx);
            int iz = (int)Math.Floor(fz);
            double tx = MathX.Fade(fx - ix);
            double tz = MathX.Fade(fz - iz);
            double v00 = context.Features.GetOrAdd(MathX.Pack(ix, iz), _compute);
            double v10 = context.Features.GetOrAdd(MathX.Pack(ix + 1, iz), _compute);
            double v01 = context.Features.GetOrAdd(MathX.Pack(ix, iz + 1), _compute);
            double v11 = context.Features.GetOrAdd(MathX.Pack(ix + 1, iz + 1), _compute);
            return MathX.Lerp(MathX.Lerp(v00, v10, tx), MathX.Lerp(v01, v11, tx), tz);
        }

        private double LatticeValue(long key)
        {
            int ix = MathX.UnpackX(key);
            int iz = MathX.UnpackZ(key);
            double n = Noise.Fbm2(_seed, ix * Frequency, iz * Frequency, 4);
            return MathX.Clamp01(0.5 + 0.5 * n);
        }
    }

    /// <summary>Adds ridged hills, scaled by how far the column sits above sea level.</summary>
    private sealed class HillsStage : IColumnStage
    {
        public string Name => "hills";
        public int Radius => 0;
        public string[] Requires => new[] { "continent" };

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
        {
            double baseMetres = sample.Surface.Metres;
            double land = MathX.Clamp01(baseMetres / 20.0);
            if (land <= 0.0)
            {
                return;
            }
            double ridge = Noise.Ridged2(context.Seed ^ 0x51115EEDUL, x / 64.0, z / 64.0, 4);
            sample.Surface = Fixed.FromMetres(baseMetres + ridge * 40.0 * land);
        }
    }

    /// <summary>Up to three candidate caves per column, clipped below the surface and above MinY + 2.</summary>
    private sealed class CaveStage : IColumnStage
    {
        private const int Candidates = 3;
        private readonly ulong _seed;
        private readonly int _minY;

        public CaveStage(ulong seed, int minY)
        {
            _seed = seed ^ 0xCAFE0C4EUL;
            _minY = minY;
        }

        public string Name => "caves";
        public int Radius => 0;
        public string[] Requires => new[] { "hills" };

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
        {
            int floor = sample.Surface.FloorCell;
            int lowest = _minY + 2;
            int highestTop = floor - 4;
            for (int slot = 0; slot < Candidates; slot++)
            {
                ulong h = Hash64.Mix3(_seed, x, slot, z);
                if (Hash64.ToUnit(h) >= 0.25)
                {
                    continue;
                }
                int height = 5 + Hash64.Below(Hash64.Mix(h, 2), 7);
                int maxBottom = highestTop - height;
                if (maxBottom < lowest)
                {
                    continue;
                }
                int bottom = lowest + Hash64.Below(Hash64.Mix(h, 1), maxBottom - lowest + 1);
                if (!sample.AddCavity(bottom, bottom + height))
                {
                    break;
                }
            }
        }
    }

    /// <summary>Water fills every non-solid, non-cavity cell below the sea surface.</summary>
    private sealed class SeaStage : IFluidStage
    {
        private readonly MaterialId _water;

        public SeaStage(MaterialId water) => _water = water;

        public string Name => "sea";
        public int Radius => 0;

        public bool TryGetFluid(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId fluid)
        {
            fluid = _water;
            return true;
        }
    }

    /// <summary>Grass or sand on top, dirt below, stone deeper, with rare ore underground.</summary>
    private sealed class StrataStage : IMaterialStage
    {
        private readonly ulong _seed;
        private readonly HillsMaterials _m;

        public StrataStage(ulong seed, HillsMaterials materials)
        {
            _seed = seed ^ 0x57A7A0UL;
            _m = materials;
        }

        public string Name => "strata";
        public int Radius => 0;

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            int floor = sample.Surface.FloorCell;
            bool beach = floor <= 2;
            int depth = floor - y;
            int dirtDepth = 2 + Hash64.Below(Hash64.Mix2(_seed, x, z), 3);
            if (depth == 0)
            {
                material = beach ? _m.Sand : _m.Grass;
            }
            else if (depth <= dirtDepth)
            {
                material = beach ? _m.Sand : _m.Dirt;
            }
            else if (y < 0 && Hash64.Below(Hash64.Mix3(_seed, x, y, z), 100) < 3)
            {
                material = _m.Ore;
            }
            else
            {
                material = _m.Stone;
            }
            return true;
        }
    }
}
