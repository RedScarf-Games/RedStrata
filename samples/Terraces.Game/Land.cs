using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities.Serialization;
using RedStrata.Gameplay;
using RedStrata.Hosting;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>
/// The land of the game: its materials and its hills. All materials are layered, so the ground may end at any height inside a cell.
/// </summary>
public sealed class Land : HeightGenerator
{
    /// <summary>How often <see cref="GameWorld.Step(Double3)"/> runs. Only water moves here, so it is seldom.</summary>
    public const int StepsPerSecond = 20;

    /// <summary>Lowest and highest cell.</summary>
    public static readonly WorldLayout Layout = new(-32, 64);

    private const ulong Seed = 7;
    private readonly BlockSet _materials = new();
    private readonly MaterialId _grass, _soil, _clay, _sandstone, _rock;

    // Raise the version when the hills change: a save remembers which generator made it.
    internal Land(bool smooth = false)
        : base("terraces:hills", 1)
    {
        // Smooth only changes how the heights are read, so the same save opens either way.
        MaterialFlags ground = BlockSet.Cube | MaterialFlags.Layered | (smooth ? MaterialFlags.Smooth : MaterialFlags.None);

        // The order gives the ids in saved worlds: add new materials at the end.
        _grass = _materials.Add("terraces:grass", 0x78A850, ground);
        _soil = _materials.Add("terraces:soil", 0x8F6644, ground);
        _clay = _materials.Add("terraces:clay", 0xB97650, ground);
        _sandstone = _materials.Add("terraces:sandstone", 0xD9BE8C, ground);
        _rock = _materials.Add("terraces:rock", 0x84868C, ground);
    }

    public MaterialRegistry Materials => _materials.Registry;

    /// <summary>What raised ground is made of.</summary>
    public MaterialId Soil => _soil;

    /// <summary>Colour of each material as 0xRRGGBB, by id.</summary>
    public ReadOnlySpan<int> Colors => _materials.Colors;

    public Roads Roads { get; } = new();

    public Water Water { get; } = new();

    /// <summary>Opens the world in a directory, or makes it. Make a <see cref="Village"/> before the first area is loaded.</summary>
    /// <param name="smooth">The ground has slopes instead of steps.</param>
    public static GameWorld Open(string directory, out Land land, int viewRadius = 8, int workerThreads = 0, Logger? log = null, bool smooth = false)
    {
        land = new Land(smooth);
        var codecs = new ComponentCodecRegistry();
        Buildings.Register(codecs);
        return GameWorld.Open(land.Options(directory) with
        {
            ViewRadius = viewRadius,
            WorkerThreads = workerThreads,
            Codecs = codecs,
            RegionData = [land.Roads, land.Water],
            FluidRule = land.Water.Start,
            Logger = log,
        });
    }

    /// <summary>The same world for a server, but dry: a client would not see the water. What is saved of it stays in the save.</summary>
    public static HostedWorldOptions OpenOnServer(string directory, bool smooth, out Land land)
    {
        land = new Land(smooth);
        return (land.Options(directory) with { RegionData = [land.Roads] }).ToHostedOptions();
    }

    private GameWorldOptions Options(string directory) => new(directory, Seed, _materials.Registry, this)
    {
        Layout = Layout,
        StepsPerSecond = StepsPerSecond,
        RegionOf = Buildings.RegionOf,
    };

    /// <summary>Height of the ground, in steps of a quarter metre.</summary>
    protected override Fixed SurfaceAt(ulong seed, int x, int z)
    {
        double metres = 12 + (Noise.Fbm2(seed, x / 110.0, z / 110.0, octaves: 2) * 20);
        return Fixed.FromMetres(Math.Round(metres * 4) / 4);
    }

    /// <summary>Grass and soil follow the ground. Below them lie level layers, so a cut through a hill shows them.</summary>
    protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) =>
        depth == 0 ? _grass
        : depth < 3 ? _soil
        : y < 2 ? _rock
        : MathX.FloorMod(y, 5) < 2 ? _clay : _sandstone;
}
