using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Deterministic base field: solid below a surface (copy of the World test fixture).</summary>
internal sealed class HostFlatField : IBaseField
{
    private readonly Fixed _surface;
    private readonly MaterialId _stone;

    public HostFlatField(Fixed surface, MaterialId stone)
    {
        _surface = surface;
        _stone = stone;
    }

    public GeneratorKey Key => new GeneratorKey("test.hosting.flat", 1);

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

/// <summary>Material set and world factory for the hosting source tests.</summary>
internal sealed class HostFixture
{
    public MaterialRegistry Registry { get; } = new MaterialRegistry();
    public MaterialId Stone { get; }
    public MaterialId Water { get; }

    public HostFixture()
    {
        Stone = Registry.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        Water = Registry.RegisterMaterial("test:water", MaterialFlags.Fluid);
        Registry.Freeze();
    }

    public VoxelWorld NewWorld(Fixed surface) =>
        new VoxelWorld(WorldLayout.Standard, Registry, new HostFlatField(surface, Stone));
}

public static class HostingSourcesTests
{
    private const int SurfaceCell = 10;
    private const double Dt = 1.0 / 60.0;

    [Test]
    public static void CharacterFallsOntoGeneratedTerrainAndRests()
    {
        var f = new HostFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceCell));
        var source = new VoxelCollisionSource(world);
        var controller = new CharacterController(new CharacterSettings());
        var state = new CharacterState(new Double3(0.5, 15, 0.5));
        var input = new CharacterInput(new Double3(0, 0, 0), false);
        var scratch = new List<Aabb>();

        for (int i = 0; i < 4 * 60; i++)
        {
            controller.Step(ref state, in input, Dt, source, null, scratch);
        }

        // Solid cell y=9 has its top at y=10; feet must rest within 0.05 m of it.
        double surfaceTop = SurfaceCell;
        Assert.Near(surfaceTop, state.Position.Y, 0.05, "feet should rest on the generated surface");
        Assert.True(state.OnGround, "character should be grounded on terrain");
    }

    [Test]
    public static void CharacterIsBlockedByThreeHighWall()
    {
        var f = new HostFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceCell));
        // Wall at x cell 5 (world x in [5,6)), three cells high on top of the surface.
        for (int y = SurfaceCell; y < SurfaceCell + 3; y++)
        {
            for (int z = -3; z <= 3; z++)
            {
                world.Fill(new Int3(5, y, z), f.Stone);
            }
        }

        var source = new VoxelCollisionSource(world);
        var controller = new CharacterController(new CharacterSettings());
        var state = new CharacterState(new Double3(0.5, SurfaceCell, 0.5));
        var input = new CharacterInput(new Double3(1, 0, 0), false);
        var scratch = new List<Aabb>();

        for (int i = 0; i < 3 * 60; i++)
        {
            controller.Step(ref state, in input, Dt, source, null, scratch);
        }

        double halfWidth = controller.Settings.Width / 2;
        Assert.True(state.Position.X + halfWidth <= 5 + 1e-6, "character must stay west of the 3 m wall");
        Assert.True(state.Position.X > 1, "character should have walked toward the wall");
    }

    [Test]
    public static void FluidSourceReportsInsideFilledWaterOnly()
    {
        var f = new HostFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceCell));
        var levels = new FluidLevelMap();

        // Fill a water column above the surface at x=20, z=0 for y in [10, 13).
        for (int y = 10; y < 13; y++)
        {
            levels.Set(FluidCells.Key(new Int3(20, y, 0)), new FluidEntry(f.Water, FluidLevelMap.SourceLevel));
        }

        var fluids = new VoxelFluidSource(world, levels);

        Assert.True(fluids.Sample(new Double3(20.5, 11.5, 0.5), out FluidSample inside), "point inside water should be in fluid");
        Assert.Near(13.0, inside.SurfaceY, 1e-9, "the surface is that of the whole column");
        levels.Set(FluidCells.Key(new Int3(20, 12, 0)), new FluidEntry(f.Water, 2));
        Assert.True(fluids.Sample(new Double3(20.5, 10.5, 0.5), out inside));
        Assert.Near(12.25, inside.SurfaceY, 1e-9);
        levels.Set(FluidCells.Key(new Int3(20, 11, 0)), new FluidEntry(f.Water, 4));
        Assert.True(fluids.Sample(new Double3(20.5, 10.5, 0.5), out inside));
        Assert.Near(11.5, inside.SurfaceY, 1e-9, "air lies between the two");

        Assert.False(fluids.Sample(new Double3(20.5, 13.5, 0.5), out _), "point above the water should not be in fluid");
    }

    /// <summary>A material flagged as fluid fills its cell, as terrain and as a placed block; an entry of the simulator wins.</summary>
    [Test]
    public static void FluidMaterialsCountAsFluid()
    {
        var registry = new MaterialRegistry();
        MaterialId water = registry.RegisterMaterial("water", MaterialFlags.Fluid);
        MaterialId lava = registry.RegisterMaterial("lava", MaterialFlags.Fluid);
        MaterialId stone = registry.RegisterMaterial("stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        MaterialId leaves = registry.RegisterMaterial("leaves", MaterialFlags.None);
        BlockStateId waterBlock = registry.RegisterBlockState("water", water);
        BlockStateId stoneBlock = registry.RegisterBlockState("stone", stone);
        registry.Freeze();
        var world = new VoxelWorld(WorldLayout.Standard, registry, new HostFlatField(Fixed.FromCells(SurfaceCell), stone));
        var levels = new FluidLevelMap();
        var fluids = new VoxelFluidSource(world, levels);
        var collision = new VoxelCollisionSource(world);
        var boxes = new List<Aabb>();

        Int3 terrain = new(1, 20, 1), block = new(2, 20, 1), both = new(3, 20, 1), covered = new(4, 20, 1), plant = new(5, 20, 1);
        world.SetSpan(terrain, water, MaterialId.Air);
        world.SetBlock(block, waterBlock);
        world.SetSpan(both, water, lava);
        world.SetSpan(covered, water, MaterialId.Air);
        world.SetBlock(covered, stoneBlock);
        world.SetSpan(plant, leaves, MaterialId.Air);

        foreach (Int3 cell in new[] { terrain, block })
        {
            Assert.True(fluids.Sample(Middle(cell), out FluidSample s));
            Assert.Equal((21.0, 1000.0), (s.SurfaceY, s.Density));
            Assert.False(collision.IsSolid(cell));
            collision.CollectBoxes(Aabb.Cell(cell), boxes);
            Assert.Equal(0, boxes.Count);
        }

        Assert.True(fluids.Sample(Middle(both), out FluidSample layer));
        Assert.Equal(3100.0, layer.Density, "the fluid layer goes first");
        Assert.False(fluids.Sample(Middle(covered), out _), "the block replaces the terrain");
        Assert.False(fluids.Sample(Middle(plant), out _));

        levels.Set(FluidCells.Key(terrain), new FluidEntry(lava, FluidLevelMap.SourceLevel / 2));
        Assert.True(fluids.Sample(new Double3(1.5, 20.25, 1.5), out FluidSample tracked));
        Assert.Equal((20.5, 3100.0), (tracked.SurfaceY, tracked.Density));
        Assert.False(fluids.Sample(new Double3(1.5, 20.75, 1.5), out _));
        levels.Set(FluidCells.Key(terrain), new FluidEntry(water, 0));
        Assert.False(fluids.Sample(Middle(terrain), out _), "level 0 is no fluid");

        static Double3 Middle(Int3 cell) => cell.ToDouble3() + new Double3(0.5, 0.5, 0.5);
    }

    /// <summary>The simulator flows through a pool of a fluid material as through air and leaves it as it was.</summary>
    [Test]
    public static void SimulatorLeavesAPoolOfAFluidMaterialAlone()
    {
        var f = new HostFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceCell));
        for (int x = 0; x < 5; x++)
        {
            for (int z = 0; z < 5; z++)
            {
                for (int y = SurfaceCell - 2; y < SurfaceCell; y++) world.SetSpan(new Int3(x, y, z), f.Water, MaterialId.Air);
            }
        }

        int edits = 0;
        world.CellEdited += _ => edits++;
        var simulator = new FluidSimulator(world, world, new FluidRules(), _ => true);
        var fluids = new VoxelFluidSource(world, simulator.Levels);
        ulong tick = 0;
        simulator.Notify(new Int3(2, SurfaceCell - 1, 2));
        Run();
        Assert.Equal((0, 0), (edits, simulator.Levels.Count), "the pool is no source");

        var source = new Int3(2, SurfaceCell + 1, 2);
        simulator.AddSource(source, f.Water);
        Run();
        Assert.True(simulator.Levels.TryGet(FluidCells.Key(new Int3(2, SurfaceCell - 2, 2)), out _), "it flows into the pool");
        simulator.RemoveSource(source);
        Run();
        Assert.Equal(0, simulator.Levels.Count);
        for (int x = 0; x < 5; x++)
        {
            for (int z = 0; z < 5; z++)
            {
                for (int y = SurfaceCell - 2; y < SurfaceCell; y++)
                {
                    CellInfo cell = world.Cell(new Int3(x, y, z));
                    Assert.Equal((f.Water, MaterialId.Air), (cell.Material, cell.Fluid));
                    Assert.True(fluids.Sample(new Double3(x + 0.5, y + 0.5, z + 0.5), out _));
                }
            }
        }

        void Run()
        {
            for (int i = 0; i < 5000 && simulator.Pending > 0; i++) simulator.Tick(++tick, 10_000);
            Assert.Equal(0, simulator.Pending);
        }
    }
}
