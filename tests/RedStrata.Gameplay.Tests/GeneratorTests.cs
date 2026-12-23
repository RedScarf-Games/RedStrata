using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

/// <summary>Block set and height generator.</summary>
public static class GeneratorTests
{
    private const ulong Seed = 1;
    private static readonly WorldLayout Layout = new(-32, 64);

    /// <summary>The generator HelloVoxel had before the framework, copied from its Terrain.cs.</summary>
    private sealed class OldHills(HelloBlocks blocks) : IWorldGenerator, IColumnStage, IMaterialStage
    {
        public GeneratorKey Key => new("hello:hills", 1);
        string IColumnStage.Name => "height";
        string IMaterialStage.Name => "layers";
        public int Radius => 0;
        public string[] Requires => [];

        public void Build(GenerationGraph g) => g.AddColumn(this).AddMaterial(this);

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
        {
            double hills = Noise.Fbm2(context.Seed, x / 48.0, z / 48.0, octaves: 3);
            sample.Surface = Fixed.FromCells(16 + (int)(hills * 14));
        }

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            int depth = (sample.Surface.Raw >> Fixed.Shift) - 1 - y;
            material = depth == 0 ? blocks.Grass : depth < 4 ? blocks.Dirt : blocks.Stone;
            return true;
        }
    }

    [Test]
    public static void HillsMatchTheOldGeneratorAndThePinnedHash()
    {
        var blocks = new HelloBlocks();
        ulong now = HashOf(new Hills(blocks), blocks);
        Assert.Equal(HashOf(new OldHills(blocks), blocks), now);
        Assert.Equal(3225477032804193602UL, now); // changing it breaks existing saves
    }

    [Test]
    public static void SaveMadeWithTheOldGeneratorOpens()
    {
        using var test = new TestWorld();
        var cell = new Int3(3, 40, -5);
        var old = new HelloBlocks();
        old.Set.Registry.Freeze();
        using (var world = new HostedWorld(new HostedWorldOptions(test.Root, new OldHills(old), Seed, Layout, old.Set.Registry)))
        {
            world.EnsureLoaded(cell);
            world.Voxels.Fill(cell, old.Brick);
        }

        var blocks = new HelloBlocks();
        using GameWorld reopened = GameWorld.Open(new GameWorldOptions(test.Root, Seed, blocks.Set.Registry, new Hills(blocks)) { Layout = Layout });
        reopened.LoadArea(cell.ToDouble3());
        Assert.Equal(blocks.Brick, reopened.Voxels.Cell(cell).Material);
    }

    [Test]
    public static void HeightIsClampedToTheLayout()
    {
        var blocks = new HelloBlocks();
        IBaseField field = GenerationGraph.Create(new Flat(blocks, (x, _) => x < 0 ? int.MinValue : int.MaxValue), Seed, Layout, blocks.Set.Registry);
        var world = new VoxelWorld(Layout, blocks.Set.Registry, field);
        Assert.True(world.Cell(new Int3(-1, Layout.MinY, 0)).Material.IsAir);
        Assert.False(world.Cell(new Int3(1, Layout.MaxY - 1, 0)).Material.IsAir);
    }

    /// <summary>Real heights; the ground is sand for x of 0 and more.</summary>
    private sealed class Dunes(MaterialId sand, MaterialId stone) : HeightGenerator("test:dunes", 1)
    {
        protected override Fixed SurfaceAt(ulong seed, int x, int z) => x == 9 ? new Fixed(int.MaxValue) : x == -9 ? new Fixed(int.MinValue) : new Fixed((10 * 256) + (x * 100));
        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => depth == 0 && x >= 0 ? sand : stone;
    }

    private sealed class Nothing : HeightGenerator
    {
        public Nothing() : base("test:nothing", 1)
        {
        }

        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => default;
    }

    [Test]
    public static void RealHeightsEndInsideACell()
    {
        var blocks = new HelloBlocks();
        MaterialId sand = blocks.Set.Add("test:sand", 0, BlockSet.Cube | MaterialFlags.Layered);
        var world = new VoxelWorld(Layout, blocks.Set.Registry, GenerationGraph.Create(new Dunes(sand, blocks.Stone), Seed, Layout, blocks.Set.Registry));
        for (int x = -5; x <= 5; x++)
        {
            Assert.True(world.TryGetSurface(x, 0, out Fixed top, out MaterialId material));
            Assert.Equal(x >= 0 ? sand : blocks.Stone, material);
            int raw = (10 * 256) + (x * 100);
            Assert.Equal(x >= 0 ? new Fixed(raw) : Fixed.FromCells(new Fixed(raw).CeilCell), top, "x " + x);
            Assert.Equal(blocks.Stone, world.Cell(new Int3(x, new Fixed(raw).CeilCell - 2, 0)).Material);
        }

        Assert.True(world.TryGetSurface(9, 0, out Fixed highest, out _));
        Assert.Equal(Fixed.FromCells(Layout.MaxY), highest);
        Assert.False(world.TryGetSurface(-9, 0, out _, out _));

        var none = new VoxelWorld(Layout, blocks.Set.Registry, GenerationGraph.Create(new Nothing(), Seed, Layout, blocks.Set.Registry));
        Assert.Throws<NotSupportedException>(() => none.TryGetSurface(0, 0, out _, out _));
    }

    /// <summary>Ore, a cave and a lake over <see cref="Flat"/>-like ground.</summary>
    private sealed class Staged(HelloBlocks blocks, MaterialId water) : HeightGenerator("test:staged", 1), IColumnStage, IMaterialStage, IFluidStage
    {
        string IColumnStage.Name => "caves";
        string IMaterialStage.Name => "ore";
        string IFluidStage.Name => "lake";
        public int Radius => 0;
        public string[] Requires => ["height"];

        protected override int HeightAt(ulong seed, int x, int z) => 10;
        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => blocks.Stone;
        protected override void AddStages(GenerationGraph graph) => graph.AddColumn(this).AddMaterial(this).AddFluid(this);

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context)
        {
            sample.AddCavity(0, 3);
            sample.FluidSurface = Fixed.FromCells(12);
        }

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            material = blocks.Brick;
            return y == 5;
        }

        public bool TryGetFluid(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId fluid)
        {
            fluid = water;
            return true;
        }
    }

    [Test]
    public static void ExtraStagesAddOreCavesAndWater()
    {
        var blocks = new HelloBlocks();
        MaterialId water = blocks.Set.Add("water", 0x3060C0, MaterialFlags.Fluid);
        IBaseField field = GenerationGraph.Create(new Staged(blocks, water), Seed, Layout, blocks.Set.Registry);
        var world = new VoxelWorld(Layout, blocks.Set.Registry, field);
        Assert.Equal(blocks.Brick, world.Cell(new Int3(0, 5, 0)).Material);
        Assert.Equal(blocks.Stone, world.Cell(new Int3(0, 6, 0)).Material);
        Assert.True(world.Cell(new Int3(0, 1, 0)).Material.IsAir, "cave");
        Assert.Equal(water, world.Cell(new Int3(0, 11, 0)).Fluid);
    }

    [Test]
    public static void TheFieldOfAWorldStaysNatural()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(new Double3(8, Flat.Top, 8));
        ColumnSample before = default, after = default;
        world.Field.SampleColumn(3, 3, ref before);
        world.Voxels.SetSurface(3, 3, Fixed.FromCells(4), MaterialId.Air);
        world.Field.SampleColumn(3, 3, ref after);
        Assert.Equal((Flat.Top, Flat.Top), (before.Surface.FloorCell, after.Surface.FloorCell));
        Assert.True(world.Voxels.TryGetSurface(3, 3, out Fixed top, out _) && top.FloorCell == 4);
    }

    [Test]
    public static void BlockSetKeepsColorsByIdAndClosesWithTheWorld()
    {
        using var test = new TestWorld();
        GameWorldOptions options = test.Options();
        BlockSet set = test.Blocks.Set;
        MaterialId first = set.Add("test:first", 0x010203);
        MaterialId bare = set.Registry.RegisterMaterial("test:bare", BlockSet.Cube);
        for (int i = 0; i < 40; i++) set.Add("test:more" + i, i);
        Assert.Equal(0, set.Colors[0]);
        Assert.Equal(0x5CA840, set.Colors[test.Blocks.Grass.Value]);
        Assert.Equal(0x010203, set.Colors[first.Value]);
        Assert.Equal(0, set.Colors[bare.Value]);
        Assert.Equal(39, set.Colors[^1]);
        Assert.Equal(set.Registry.MaterialCount, set.Colors.Length);

        using GameWorld world = GameWorld.Open(options);
        Assert.Throws<InvalidOperationException>(() => set.Add("test:late", 1));
    }

    private static ulong HashOf(IWorldGenerator generator, HelloBlocks blocks)
    {
        var world = new VoxelWorld(Layout, blocks.Set.Registry, GenerationGraph.Create(generator, Seed, Layout, blocks.Set.Registry));
        ulong hash = 0;
        for (int x = -80; x < 80; x++)
        {
            for (int z = -80; z < 80; z++)
            {
                for (int y = Layout.MinY; y < Layout.MaxY; y++) hash = Hash64.Mix(hash, world.Cell(new Int3(x, y, z)).Material.Value);
            }
        }

        return hash;
    }
}
