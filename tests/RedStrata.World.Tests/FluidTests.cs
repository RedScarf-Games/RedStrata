using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Fluids;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Tests for the cellular fluid simulator. Surface is at y=10: stone below, air at y>=10.</summary>
public sealed class FluidTests
{
    private static int LevelAt(FluidSimulator sim, Int3 cell)
        => sim.Levels.TryGet(FluidCells.Key(cell), out FluidEntry e) ? e.Level : 0;

    private static void RunUntilQuiet(FluidSimulator sim)
    {
        ulong tick = 0;
        while (sim.Pending > 0 && tick < 5000)
        {
            sim.Tick(tick, int.MaxValue);
            tick++;
        }
    }

    private static FluidRules Rules(VoxelFixture f, FluidSettings settings)
    {
        FluidRules rules = new();
        rules.Set(f.Water, settings);
        return rules;
    }

    [Test]
    public void FluidSpreadsToMaxSpreadWithDecreasingLevels()
    {
        VoxelFixture f = new();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, false)), _ => true);
        sim.AddSource(new Int3(5, 10, 5), f.Water);
        RunUntilQuiet(sim);
        for (int d = 1; d <= 7; d++)
            Assert.Equal(8 - d, LevelAt(sim, new Int3(5 + d, 10, 5)));
        Assert.Equal(0, LevelAt(sim, new Int3(13, 10, 5)));
    }

    [Test]
    public void FluidFallsOffLedgeBeforeSpreading()
    {
        VoxelFixture f = new();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, false)), _ => true);
        sim.AddSource(new Int3(5, 12, 5), f.Water);
        RunUntilQuiet(sim);
        Assert.Equal(7, LevelAt(sim, new Int3(5, 11, 5)));
        Assert.Equal(7, LevelAt(sim, new Int3(5, 10, 5)));
        Assert.Equal(0, LevelAt(sim, new Int3(6, 12, 5)));
        Assert.True(LevelAt(sim, new Int3(6, 10, 5)) > 0);
    }

    [Test]
    public void FluidFlowsTowardNearbyHole()
    {
        VoxelFixture f = new();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        world.Excavate(new Int3(8, 9, 5));
        FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, false)), _ => true);
        sim.AddSource(new Int3(5, 10, 5), f.Water);
        RunUntilQuiet(sim);
        Assert.Equal(7, LevelAt(sim, new Int3(8, 9, 5)));
        Assert.Equal(0, LevelAt(sim, new Int3(4, 10, 5)));
    }

    [Test]
    public void FluidRemovingSourceDrainsEverything()
    {
        VoxelFixture f = new();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, false)), _ => true);
        Int3 source = new(5, 10, 5);
        sim.AddSource(source, f.Water);
        RunUntilQuiet(sim);
        sim.RemoveSource(source);
        RunUntilQuiet(sim);
        Assert.Equal(0, sim.Levels.Count);
        Assert.True(world.Cell(new Int3(7, 10, 5)).Fluid.IsAir);
    }

    [Test]
    public void FluidInfiniteSourceRuleFillsBetweenTwoSources()
    {
        VoxelFixture f = new();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, true)), _ => true);
        sim.AddSource(new Int3(4, 10, 5), f.Water);
        sim.AddSource(new Int3(6, 10, 5), f.Water);
        RunUntilQuiet(sim);
        Assert.Equal(8, LevelAt(sim, new Int3(5, 10, 5)));
        Assert.True(world.Cell(new Int3(5, 10, 5)).Fluid == f.Water);
    }

    [Test]
    public void FluidBudgetedRunMatchesUnbudgetedFinalState()
    {
        VoxelFixture f = new();
        VoxelWorld full = f.NewWorld(Fixed.FromCells(10));
        full.Excavate(new Int3(8, 9, 5));
        FluidSimulator fullSim = new(full, full, Rules(f, new FluidSettings(1, 7, false)), _ => true);
        fullSim.AddSource(new Int3(5, 10, 5), f.Water);
        RunUntilQuiet(fullSim);

        VoxelWorld budgeted = f.NewWorld(Fixed.FromCells(10));
        budgeted.Excavate(new Int3(8, 9, 5));
        FluidSimulator budgetSim = new(budgeted, budgeted, Rules(f, new FluidSettings(1, 7, false)), _ => true);
        budgetSim.AddSource(new Int3(5, 10, 5), f.Water);
        ulong tick = 0;
        while (budgetSim.Pending > 0 && tick < 5000)
        {
            budgetSim.Tick(tick, 3);
            tick++;
        }
        Assert.Equal(0, budgetSim.Pending);
        Assert.True(fullSim.Levels.Hash() == budgetSim.Levels.Hash());
    }

    [Test]
    public void FluidIdenticalRunsProduceIdenticalStateHash()
    {
        ulong Run()
        {
            VoxelFixture f = new();
            VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
            world.Excavate(new Int3(8, 9, 5));
            FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, false)), _ => true);
            sim.AddSource(new Int3(5, 10, 5), f.Water);
            RunUntilQuiet(sim);
            return sim.Levels.Hash();
        }
        Assert.True(Run() == Run());
    }

    [Test]
    public void FluidInactiveChunkStopsSpread()
    {
        VoxelFixture f = new();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        FluidSimulator sim = new(world, world, Rules(f, new FluidSettings(1, 7, false)), c => c.X == 0);
        sim.AddSource(new Int3(14, 10, 5), f.Water);
        for (ulong tick = 0; tick < 200; tick++) sim.Tick(tick, int.MaxValue);
        Assert.True(LevelAt(sim, new Int3(15, 10, 5)) > 0);
        Assert.Equal(0, LevelAt(sim, new Int3(16, 10, 5)));
        Assert.Equal(0, LevelAt(sim, new Int3(17, 10, 5)));
    }

    /// <summary>Fluid shares a cell with a block. The block's material must not get into the terrain below it.</summary>
    [Test]
    public void FluidDoesNotTurnABlockIntoTerrain()
    {
        MaterialRegistry materials = new();
        MaterialId stone = materials.RegisterMaterial("test:stone", MaterialFlags.Solid);
        MaterialId water = materials.RegisterMaterial("test:water", MaterialFlags.Fluid);
        BlockStateId full = materials.RegisterBlockState("test:stone", stone);
        BlockStateId open = materials.RegisterBlockState("test:sign", materials.RegisterMaterial("test:sign", MaterialFlags.None));
        materials.Freeze();
        VoxelWorld world = new(WorldLayout.Standard, materials, new FlatField(Fixed.FromCells(10), stone, 0, 0));
        FluidRules rules = new();
        rules.Set(water, new FluidSettings(1, 7, false));
        FluidSimulator sim = new(world, world, rules, _ => true);
        var source = new Int3(5, 10, 5);
        var beside = new Int3(6, 10, 5);
        world.SetBlock(beside, open); // water flows through it
        sim.AddSource(source, water);
        RunUntilQuiet(sim);
        Assert.Equal(7, LevelAt(sim, beside));
        world.SetBlock(source, full); // closes the source, whose cell loses its water
        sim.RemoveSource(source);
        RunUntilQuiet(sim);
        foreach (Int3 cell in new[] { source, beside })
        {
            Assert.False(world.Cell(cell).Block.IsNone);
            world.SetBlock(cell, default);
            Assert.True(world.Cell(cell).Material.IsAir, "terrain appeared at " + cell);
        }
    }
}
