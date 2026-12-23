using System;
using System.Collections.Generic;
using RedStrata.Core;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Simulation;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Simulation.Tests;

/// <summary>Component used by the transaction tests.</summary>
internal struct TxHealth
{
    public int Value;
}

/// <summary>Flat base field: solid stone below a surface, air above.</summary>
internal sealed class TxFlatField : IBaseField
{
    private readonly Fixed _surface;
    private readonly MaterialId _stone;

    public TxFlatField(Fixed surface, MaterialId stone)
    {
        _surface = surface;
        _stone = stone;
    }

    public GeneratorKey Key => new GeneratorKey("test.tx.flat", 1);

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

/// <summary>Shared engine state for the transaction tests.</summary>
internal sealed class TxFixture
{
    public MaterialRegistry Registry { get; } = new MaterialRegistry();
    public MaterialId Stone { get; }
    public MaterialId Water { get; }
    public BlockStateId PlankState { get; }
    public VoxelWorld Voxels { get; }
    public EntityWorld Entities { get; } = new EntityWorld();
    public EventBus Events { get; } = new EventBus();
    public TransactionCoordinator Coordinator { get; } = new TransactionCoordinator();

    /// <param name="placeholder">Adds a material that the game dropped, as an opened world does. It is the last one.</param>
    public TxFixture(bool placeholder = false)
    {
        Stone = Registry.RegisterMaterial("test:tx_stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        var plank = Registry.RegisterMaterial("test:tx_plank", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        Water = Registry.RegisterMaterial("test:tx_water", MaterialFlags.Fluid);
        PlankState = Registry.RegisterBlockState("test:tx_plank_block", plank);
        Registry.Freeze();
        MaterialRegistry registry = Registry;
        if (placeholder)
        {
            var old = new MaterialRegistry();
            old.RegisterMaterial("test:tx_gone", MaterialFlags.Solid);
            var palette = new RedStrata.World.Serialization.WorldPalette();
            palette.Bind(old, out _, out _);
            palette.Bind(Registry, out registry, out _);
        }

        Voxels = new VoxelWorld(WorldLayout.Standard, registry, new TxFlatField(new Fixed(10 * 256), Stone));
    }

    /// <summary>Returns the outcome recorded for a source id in the current tick's results.</summary>
    public TransactionOutcome OutcomeOf(int sourceId)
    {
        foreach (var r in Events.Current<TransactionResult>())
        {
            if (r.SourceId == sourceId)
            {
                return r.Outcome;
            }
        }
        throw new InvalidOperationException("No result for source " + sourceId + ".");
    }
}

public sealed class TransactionTests
{
    private static readonly Int3 Air = new Int3(0, 20, 0);

    [Test]
    public void TransactionCommitAppliesVoxelAndEntityTogether()
    {
        var fx = new TxFixture();
        var entity = fx.Entities.Create();

        var tx = fx.Coordinator.Begin(1);
        tx.SetSpan(Air, fx.Stone, default);
        tx.Add(entity, new TxHealth { Value = 5 });
        fx.Coordinator.Submit(tx);

        int committed = fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);

        Assert.Equal(1, committed);
        Assert.Equal(TransactionOutcome.Committed, fx.OutcomeOf(1));
        Assert.Equal(fx.Stone, fx.Voxels.Cell(Air).Material);
        Assert.True(fx.Entities.TryGet<TxHealth>(entity, out var health));
        Assert.Equal(5, health.Value);
    }

    [Test]
    public void TransactionFailedPreconditionAppliesNothing()
    {
        var fx = new TxFixture();
        var entity = fx.Entities.Create();

        var tx = fx.Coordinator.Begin(1);
        tx.ExpectCell(Air, fx.Stone); // the cell is air, so this fails
        tx.SetSpan(Air, fx.Stone, default);
        tx.Add(entity, new TxHealth { Value = 9 });
        fx.Coordinator.Submit(tx);

        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);

        Assert.Equal(TransactionOutcome.PreconditionFailed, fx.OutcomeOf(1));
        Assert.Equal(default(MaterialId), fx.Voxels.Cell(Air).Material);
        Assert.False(fx.Entities.TryGet<TxHealth>(entity, out _));
    }

    [Test]
    public void TransactionConflictingClaimsResolveDeterministically()
    {
        // Submit in both orders across two independent worlds; the lower source id must win both times.
        for (int order = 0; order < 2; order++)
        {
            var fx = new TxFixture();
            var first = fx.Coordinator.Begin(1);
            first.ClaimCell(Air);
            first.SetSpan(Air, fx.Stone, default);
            var second = fx.Coordinator.Begin(2);
            second.ClaimCell(Air);
            second.SetSpan(Air, fx.Stone, default);

            if (order == 0)
            {
                fx.Coordinator.Submit(second);
                fx.Coordinator.Submit(first);
            }
            else
            {
                fx.Coordinator.Submit(first);
                fx.Coordinator.Submit(second);
            }

            fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);

            Assert.Equal(TransactionOutcome.Committed, fx.OutcomeOf(1));
            Assert.Equal(TransactionOutcome.Conflict, fx.OutcomeOf(2));
        }
    }

    [Test]
    public void TransactionRollbackOnApplyFailureRestoresCells()
    {
        var fx = new TxFixture();
        var outOfLayout = new Int3(0, 500, 0);

        var tx = fx.Coordinator.Begin(1);
        tx.SetSpan(Air, fx.Stone, default);
        tx.SetSpan(outOfLayout, fx.Stone, default); // throws inside the layout check
        fx.Coordinator.Submit(tx);

        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);

        Assert.Equal(TransactionOutcome.ApplyFailed, fx.OutcomeOf(1));
        Assert.Equal(default(MaterialId), fx.Voxels.Cell(Air).Material);
    }

    /// <summary>Real heights come back too: of the edited cell, and of the land that an undone edit had covered.</summary>
    [Test]
    public void TransactionRollbackRestoresPartlyFilledCells()
    {
        var registry = new MaterialRegistry();
        MaterialId stone = registry.RegisterMaterial("test:stone", MaterialFlags.Solid);
        MaterialId sand = registry.RegisterMaterial("test:sand", MaterialFlags.Solid | MaterialFlags.Layered);
        BlockStateId plank = registry.RegisterBlockState("test:plank", stone);
        registry.Freeze();
        var top = new Int3(3, 9, 3);
        var above = new Int3(3, 10, 3);
        var ops = new Action<WorldTransaction>[]
        {
            tx => tx.SetSpan(above, stone, default),
            tx => { tx.Fill(above, sand); tx.Excavate(above); },
            tx => tx.Excavate(top),
            tx => tx.SetSpan(top, sand, default),
            tx => { tx.SetBlock(top, plank); tx.Fill(top, stone); tx.Fill(above, stone); },
        };
        for (int i = 0; i < ops.Length; i++)
        {
            foreach (bool hadBlock in new[] { false, true })
            {
                // Natural land: the top cell is filled to 9.25 m.
                var world = new VoxelWorld(WorldLayout.Standard, registry, new TxFlatField(new Fixed(9 * 256 + 64), sand));
                if (hadBlock) world.SetBlock(top, plank);
                var written = new List<Int3>();
                world.CellWritten = (cell, _, _) => written.Add(cell);
                var fx = new TxFixture();
                WorldTransaction tx = fx.Coordinator.Begin(1);
                ops[i](tx);
                tx.SetSpan(new Int3(0, 500, 0), stone, default); // throws
                fx.Coordinator.Submit(tx);
                fx.Coordinator.CommitAll(fx.Entities, world, fx.Events, 1);
                Assert.Equal(TransactionOutcome.ApplyFailed, fx.OutcomeOf(1));
                Assert.True(world.TryGetSurface(3, 3, out Fixed height, out MaterialId material) && material == sand, "case " + i);
                Assert.Equal(9 * 256 + 64, height.Raw, "case " + i);
                if (i < 2) Assert.False(written.Contains(top), "the land below counts as written");
            }
        }
    }

    /// <summary>
    /// A failed transaction puts back terrain, fluid and block, each into its own layer: once the block is gone, the cell is
    /// what it was before the block.
    /// </summary>
    [Test]
    public void TransactionRollbackKeepsBlocksOutOfTheTerrain()
    {
        var ops = new (string Name, Action<WorldTransaction, TxFixture> Do)[]
        {
            ("place", static (tx, fx) => tx.SetBlock(Air, fx.PlankState)),
            ("place and dig", static (tx, fx) => { tx.SetBlock(Air, fx.PlankState); tx.Excavate(Air); }),
            ("remove", static (tx, _) => tx.SetBlock(Air, default)),
            ("dig", static (tx, _) => tx.Excavate(Air)),
            ("fill", static (tx, fx) => tx.Fill(Air, fx.Stone)),
            ("span", static (tx, fx) => tx.SetSpan(Air, fx.Stone, default)),
        };
        foreach ((string name, Action<WorldTransaction, TxFixture> act) in ops)
        {
            foreach (bool hadBlock in new[] { false, true })
            {
                foreach (bool stone in new[] { false, true })
                {
                    string at = name + ", block before: " + hadBlock + ", stone before: " + stone;
                    var fx = new TxFixture();
                    MaterialId terrain = stone ? fx.Stone : default;
                    fx.Voxels.SetSpan(Air, terrain, fx.Water);
                    if (hadBlock) fx.Voxels.SetBlock(Air, fx.PlankState);

                    WorldTransaction tx = fx.Coordinator.Begin(1);
                    act(tx, fx);
                    tx.SetSpan(new Int3(0, 500, 0), fx.Stone, default); // outside the layout: throws
                    fx.Coordinator.Submit(tx);
                    fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);

                    Assert.Equal(TransactionOutcome.ApplyFailed, fx.OutcomeOf(1), at);
                    Assert.Equal(hadBlock ? fx.PlankState : default, fx.Voxels.Cell(Air).Block, at);
                    fx.Voxels.SetBlock(Air, default);
                    Assert.Equal(terrain, fx.Voxels.Cell(Air).Material, "terrain, " + at);
                    Assert.Equal(fx.Water, fx.Voxels.Cell(Air).Fluid, "fluid, " + at);
                }
            }
        }
    }

    [Test]
    public void TransactionResultsArePublishedToEventBus()
    {
        var fx = new TxFixture();

        var tx = fx.Coordinator.Begin(7);
        tx.SetSpan(Air, fx.Stone, default);
        fx.Coordinator.Submit(tx);

        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 42);

        var results = fx.Events.Current<TransactionResult>();
        Assert.Equal(1, results.Length);
        Assert.Equal(7, results[0].SourceId);
        Assert.Equal(42UL, results[0].Tick);
        Assert.Equal(TransactionOutcome.Committed, results[0].Outcome);
    }

    [Test]
    public void TransactionPooledSteadyStateAllocatesNothing()
    {
        var fx = new TxFixture();
        const int warmUp = 20;
        const int measured = 500;

        for (int i = 0; i < warmUp; i++)
        {
            RunOneCommit(fx, i);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < measured; i++)
        {
            RunOneCommit(fx, warmUp + i);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0L, allocated);
    }

    /// <summary>A build on content that the game dropped fails as a whole; digging it is allowed and can be undone.</summary>
    [Test]
    public static void ATransactionDoesNotReplaceAPlaceholder()
    {
        var fx = new TxFixture(placeholder: true);
        var gone = new MaterialId((ushort)(fx.Voxels.Materials.MaterialCount - 1));
        var cell = new Int3(1, 20, 1);
        var other = new Int3(2, 20, 1);
        fx.Voxels.SetSpan(cell, gone, MaterialId.Air);
        Assert.True(fx.Voxels.IsMissing(cell));

        WorldTransaction build = fx.Coordinator.Begin(1);
        build.Fill(other, fx.Stone);
        build.Fill(cell, fx.Stone);
        fx.Coordinator.Submit(build);
        WorldTransaction dig = fx.Coordinator.Begin(2);
        dig.Excavate(cell);
        dig.Fill(new Int3(1, 100_000, 1), fx.Stone); // fails, so the dig is undone
        fx.Coordinator.Submit(dig);
        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);
        Assert.True(fx.Voxels.IsMissing(cell));
        Assert.Equal(MaterialId.Air, fx.Voxels.Cell(other).Material, "half of the transaction stayed");

        // A block beside it comes back as well.
        var both = new Int3(3, 20, 1);
        fx.Voxels.SetBlock(both, fx.PlankState);
        fx.Voxels.SetSpan(both, gone, MaterialId.Air);
        WorldTransaction digBoth = fx.Coordinator.Begin(4);
        digBoth.Excavate(both);
        digBoth.Fill(new Int3(1, 100_000, 1), fx.Stone);
        fx.Coordinator.Submit(digBoth);
        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 1);
        Assert.Equal(fx.PlankState, fx.Voxels.Cell(both).Block);
        Assert.Equal(gone, fx.Voxels.TerrainMaterial(both));

        WorldTransaction replace = fx.Coordinator.Begin(3);
        replace.Excavate(cell);
        replace.Fill(cell, fx.Stone);
        fx.Coordinator.Submit(replace);
        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, 2);
        Assert.Equal(fx.Stone, fx.Voxels.Cell(cell).Material);
    }

    private static void RunOneCommit(TxFixture fx, int i)
    {
        // Voxel writes are excluded: VoxelWorld.SetSpan allocates per call (outside this module),
        // so this measures the coordinator's pooled transaction and event-publish path only.
        var tx = fx.Coordinator.Begin(1);
        fx.Coordinator.Submit(tx);
        fx.Coordinator.CommitAll(fx.Entities, fx.Voxels, fx.Events, (ulong)i);
        fx.Events.AdvanceTick();
    }
}
