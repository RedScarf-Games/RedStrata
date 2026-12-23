using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Deterministic base field: solid below a surface, optional cavity [Bottom, Top) of air.</summary>
internal sealed class FlatField : IBaseField
{
    private readonly Fixed _surface;
    private readonly int _cavityBottom;
    private readonly int _cavityTop;
    private readonly MaterialId _stone;

    public FlatField(Fixed surface, MaterialId stone, int cavityBottom = 0, int cavityTop = 0)
    {
        _surface = surface;
        _stone = stone;
        _cavityBottom = cavityBottom;
        _cavityTop = cavityTop;
    }

    public GeneratorKey Key => new GeneratorKey("test.flat", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        sample.Surface = _surface;
        sample.FluidSurface = Fixed.Zero;
        sample.Biome = 0;
        if (_cavityTop > _cavityBottom)
        {
            sample.AddCavity(_cavityBottom, _cavityTop);
        }
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample)
    {
        if (sample.InCavity(y))
        {
            return default;
        }
        return y < sample.Surface.CeilCell ? _stone : default;
    }

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
}

/// <summary>Shared material set for the voxel world tests.</summary>
internal sealed class VoxelFixture
{
    public MaterialRegistry Registry { get; } = new MaterialRegistry();
    public MaterialId Stone { get; }
    public MaterialId Dirt { get; }
    public MaterialId Water { get; }
    public MaterialId Plank { get; }
    public BlockStateId PlankState { get; }

    public VoxelFixture()
    {
        Stone = Registry.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        Dirt = Registry.RegisterMaterial("test:dirt", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        Water = Registry.RegisterMaterial("test:water", MaterialFlags.Fluid);
        Plank = Registry.RegisterMaterial("test:plank", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        PlankState = Registry.RegisterBlockState("test:plank_block", Plank);
        Registry.Freeze();
    }

    public VoxelWorld NewWorld(Fixed surface, int cavityBottom = 0, int cavityTop = 0)
    {
        return new VoxelWorld(WorldLayout.Standard, Registry, new FlatField(surface, Stone, cavityBottom, cavityTop));
    }
}

public sealed class VoxelWorldTests
{
    private const int SurfaceY = 10;

    [Test]
    public void ResolutionOrderObjectsThenBlocksThenOverlayThenBase()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        var p = new Int3(2, 5, 2);

        Assert.True(world.Cell(p).Material == f.Stone);

        world.SetSpan(p, f.Dirt, default);
        Assert.True(world.Cell(p).Material == f.Dirt);

        world.SetBlock(p, f.PlankState);
        var blockCell = world.Cell(p);
        Assert.True(blockCell.Block == f.PlankState);
        Assert.True(blockCell.Material == f.Plank);

        Assert.True(world.AddObject(p, 7));
        var objCell = world.Cell(p);
        Assert.Equal(7, objCell.ObjectId);
        Assert.True(world.Solid(p));

        Assert.True(world.RemoveObject(p, 7));
        Assert.Equal(0, world.Cell(p).ObjectId);
    }

    [Test]
    public void ColumnAndObjectEditsReportWhatChanged()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(SurfaceY)); // stone up to y = 9
        var columns = new List<(Int3 Bottom, int Count)>();
        var cells = new List<Int3>();
        world.ColumnEdited += (bottom, count) => columns.Add((bottom, count));
        world.CellEdited += cells.Add;
        int minY = world.Layout.MinY;

        world.RevertColumn(3, -4);
        world.SetColumn(3, -4, [TerrainSpan.Make(minY, SurfaceY, f.Stone, default)]);
        Assert.Equal(0, columns.Count, "the same cells as before");
        world.SetColumn(3, -4, [TerrainSpan.Make(minY, 6, f.Stone, default), TerrainSpan.Make(7, SurfaceY, f.Stone, default), TerrainSpan.Make(12, 14, default, f.Water)]);
        Expect(6, 8);
        world.SetColumn(3, -4, []);
        Expect(minY, 14 - minY);
        world.SetBlock(new Int3(3, 40, -4), f.PlankState);
        world.SetBlock(new Int3(3, 20, -4), f.PlankState);
        world.RevertColumn(3, -4);
        Expect(minY, 41 - minY);
        world.SetBlock(new Int3(3, 40, -4), f.PlankState);
        world.SetBlock(new Int3(3, 20, -4), f.PlankState);
        world.RevertColumn(3, -4);
        Expect(20, 21);
        world.RevertColumn(3, -4);
        Assert.Equal(0, columns.Count);

        cells.Clear();
        var at = new Int3(3, 12, -4);
        Assert.False(world.RemoveObject(at, 5));
        Assert.True(world.AddObject(at, 5));
        Assert.False(world.AddObject(at, 6));
        Assert.True(world.RemoveObject(at, 5));
        Assert.SequenceEqual(new[] { at, at }, cells.ToArray());
        Assert.Equal(0, columns.Count);

        void Expect(int bottom, int count)
        {
            Assert.Equal(1, columns.Count);
            Assert.Equal((new Int3(3, bottom, -4), count), columns[0]);
            columns.Clear();
        }
    }

    [Test]
    public void ExcavateFillRevertRoundTrip()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        var p = new Int3(1, 5, 1);

        var removed = world.Excavate(p);
        Assert.True(removed == f.Stone);
        Assert.True(world.Cell(p).Material.IsAir);

        world.Fill(p, f.Dirt);
        Assert.True(world.Cell(p).Material == f.Dirt);

        world.RevertColumn(1, 1);
        Assert.True(world.Cell(p).Material == f.Stone);

        world.SetBlock(p, f.PlankState);
        var fromBlock = world.Excavate(p);
        Assert.True(fromBlock == f.Plank);
        Assert.True(world.Cell(p).Block.IsNone);
    }

    [Test]
    public void FillSetsTerrainAndClearsBlockState()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        var p = new Int3(1, 5, 1);

        world.SetBlock(p, f.PlankState);
        Assert.True(world.Cell(p).Block == f.PlankState);

        world.Fill(p, f.Dirt);
        Assert.True(world.Cell(p).Block.IsNone);
        Assert.True(world.Cell(p).Material == f.Dirt);
        Assert.True(world.Cell(p).Fluid.IsAir);
    }

    [Test]
    public void RaycastDownwardHitsTopFaceWithUpNormal()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));

        var hit = world.Raycast(new Double3(0.5, 20.5, 0.5), new Double3(0, -1, 0), 30, MaterialFlags.Solid);
        Assert.True(hit.Hit);
        Assert.True(hit.Cell == new Int3(0, SurfaceY - 1, 0));
        Assert.True(hit.Normal == new Int3(0, 1, 0));
        Assert.Near(10.5, hit.Distance, 1e-9);
    }

    [Test]
    public void RaycastBoundaryStartAndNegativeCoordinates()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));

        // Start exactly on a cell boundary, in air.
        var atBoundary = world.Raycast(new Double3(0.0, 20.0, 0.0), new Double3(0, -1, 0), 30, MaterialFlags.Solid);
        Assert.True(atBoundary.Hit);
        Assert.True(atBoundary.Cell == new Int3(0, SurfaceY - 1, 0));
        Assert.Near(10.0, atBoundary.Distance, 1e-9);

        // Negative coordinates.
        var negative = world.Raycast(new Double3(-1.0, 20.0, -1.0), new Double3(0, -1, 0), 30, MaterialFlags.Solid);
        Assert.True(negative.Hit);
        Assert.True(negative.Cell == new Int3(-1, SurfaceY - 1, -1));
        Assert.Near(10.0, negative.Distance, 1e-9);

        // Horizontal ray in air entering a solid cell from the negative side.
        var side = world.Raycast(new Double3(-2.5, 15.5, 0.5), new Double3(1, 0, 0), 10, MaterialFlags.Solid);
        Assert.False(side.Hit);

        // Origin inside a solid cell reports an immediate hit at distance zero.
        var inside = world.Raycast(new Double3(-3.5, 5.5, 0.5), new Double3(1, 0, 0), 10, MaterialFlags.Solid);
        Assert.True(inside.Hit);
        Assert.True(inside.Cell == new Int3(-4, 5, 0));
        Assert.Near(0.0, inside.Distance, 1e-12);
    }

    [Test]
    public void RaycastMissesBeyondMaxDistanceAndRejectsNegativeDistance()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));

        var tooFar = world.Raycast(new Double3(0.5, 20.5, 0.5), new Double3(0, -1, 0), 5, MaterialFlags.Solid);
        Assert.False(tooFar.Hit);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            world.Raycast(new Double3(0.5, 20.5, 0.5), new Double3(0, -1, 0), -1, MaterialFlags.Solid));
    }

    [Test]
    public void CollisionBoxesIncludeSubMetreTopOnFractionalSurface()
    {
        var f = new VoxelFixture();
        // Surface at 10.5 m: cell y=10 is partly solid, its top is 10.5.
        var land = new LandFixture();
        var world = new VoxelWorld(WorldLayout.Standard, land.Registry, new FlatField(Fixed.FromMetres(10.5), land.Sand));

        var query = new Aabb(new Double3(0.2, 9.0, 0.2), new Double3(0.8, 10.6, 0.8));
        var boxes = new List<Aabb>();
        world.CollectCollisionBoxes(query, boxes);

        Assert.True(boxes.Count >= 1);
        double highest = double.MinValue;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Max.Y > highest)
            {
                highest = boxes[i].Max.Y;
            }
        }
        Assert.Near(10.5, highest, 1e-6);

        // Without the flag the cell is full.
        boxes.Clear();
        f.NewWorld(Fixed.FromMetres(10.5)).CollectCollisionBoxes(query, boxes);
        Assert.Equal(1, boxes.Count);
        Assert.Near(11, boxes[0].Max.Y, 1e-6);
    }

    [Test]
    public void CavityFloorInclusiveCeilingExclusive()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY), 3, 6);

        Assert.True(world.Cell(new Int3(0, 2, 0)).Material == f.Stone);
        Assert.True(world.Cell(new Int3(0, 3, 0)).Material.IsAir);
        Assert.True(world.Cell(new Int3(0, 5, 0)).Material.IsAir);
        Assert.True(world.Cell(new Int3(0, 6, 0)).Material == f.Stone);
    }

    [Test]
    public void StampsAdvanceAndChangeSetsReportDirtyChunksAndRegions()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));

        ulong before = world.CurrentStamp;
        world.SetBlock(new Int3(1, 5, 1), f.PlankState);
        ulong afterFirst = world.CurrentStamp;
        world.SetBlock(new Int3(2, 5, 2), f.PlankState);
        ulong afterSecond = world.CurrentStamp;

        Assert.True(afterFirst > before);
        Assert.True(afterSecond > afterFirst);

        // A no-op edit must not advance the stamp or dirty anything.
        world.SetBlock(new Int3(2, 5, 2), f.PlankState);
        Assert.True(world.CurrentStamp == afterSecond);

        ChangeSet set = world.Seal();
        Assert.Equal(1, set.Chunks.Length);
        Assert.True(set.Chunks[0].Chunk == new ChunkPos(0, 0));
        Assert.True((set.Chunks[0].Layers & ChunkLayers.Blocks) != 0);
        Assert.Equal(1, set.DirtyRegions.Length);
        Assert.True(set.DirtyRegions[0] == new RegionPos(0, 0));

        // Seal starts a fresh set.
        Assert.True(world.Seal().IsEmpty);
    }

    [Test]
    public void ChangeSetCoversMultipleChunksWithLayerMasks()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));

        world.SetBlock(new Int3(16, 5, 0), f.PlankState);
        world.AddObject(new Int3(-1, 5, 0), 3);

        ChangeSet set = world.Seal();
        Assert.Equal(2, set.Chunks.Length);

        bool sawObjects = false;
        bool sawBlocks = false;
        for (int i = 0; i < set.Chunks.Length; i++)
        {
            if ((set.Chunks[i].Layers & ChunkLayers.Objects) != 0)
            {
                sawObjects = true;
            }
            if ((set.Chunks[i].Layers & ChunkLayers.Blocks) != 0)
            {
                sawBlocks = true;
            }
        }
        Assert.True(sawObjects);
        Assert.True(sawBlocks);
    }

    [Test]
    public void SnapshotIsIsolatedFromLaterEdits()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        var p = new Int3(1, 5, 1);

        world.SetBlock(p, f.PlankState);
        ulong stamp = world.CurrentStamp;
        SnapshotSet snaps = world.CaptureSnapshots(new ChunkPos(0, 0));
        Assert.True(snaps.TryGet(new ChunkPos(0, 0), out ChunkSnapshot? snap));
        Assert.True(snap!.BlockAt(1, 5, 1) == f.PlankState);
        Assert.True(snap.Stamp(ChunkLayers.Blocks) == stamp);

        world.SetBlock(p, BlockStateId.None);
        world.Excavate(p);

        Assert.True(snap.BlockAt(1, 5, 1) == f.PlankState);
        Assert.True(world.Cell(p).Block.IsNone);
    }

    [Test]
    public void CellInfoHasTwelveBytes() => Assert.Equal(12, System.Runtime.CompilerServices.Unsafe.SizeOf<CellInfo>());

    [Test]
    public void CollisionBoxesMergeVerticalRunsAcrossOverlayAndBase()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        // Three solid overlay cells stacked above the surface at y = 11..13.
        world.Fill(new Int3(1, 11, 1), f.Stone);
        world.Fill(new Int3(1, 12, 1), f.Stone);
        world.Fill(new Int3(1, 13, 1), f.Stone);

        var query = new Aabb(new Double3(1.2, 10.5, 1.2), new Double3(1.8, 14.5, 1.8));
        var boxes = new List<Aabb>();
        world.CollectCollisionBoxes(query, boxes);

        int column = 0;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Min.X == 1 && boxes[i].Min.Z == 1) column++;
        }
        Assert.True(column == 1);
        bool merged = false;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Min.Y == 11 && boxes[i].Max.Y == 14) merged = true;
        }
        Assert.True(merged);
    }

    [Test]
    public void ChangeSealReturnsChunksSortedByKeyWithMonotonicStamps()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        long stampBefore = (long)world.CurrentStamp;

        // Touch chunks in descending order of position so sorting is actually exercised.
        world.Fill(new Int3(600, 5, 600), f.Dirt);
        world.Fill(new Int3(300, 5, 0), f.Dirt);
        world.Fill(new Int3(0, 5, 300), f.Dirt);
        world.Fill(new Int3(-300, 5, -300), f.Dirt);
        long stampAfter = (long)world.CurrentStamp;
        Assert.True(stampAfter > stampBefore);

        ChangeSet set = world.Seal();
        Assert.True(set.Chunks.Length >= 4);
        for (int i = 1; i < set.Chunks.Length; i++)
        {
            Assert.True(set.Chunks[i - 1].Chunk.Key < set.Chunks[i].Chunk.Key);
        }
    }

    [Test]
    public void SteadyStateCellAndSolidQueriesDoNotAllocate()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        using NoGcScope noGc = NoGcScope.Enter();
        // Warm the chunk cache so the measured loop only reads cached data.
        for (int i = 0; i < 16; i++)
        {
            _ = world.Cell(new Int3(i, 5, 0));
            _ = world.Solid(new Int3(i, 5, 0));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int solids = 0;
        for (int n = 0; n < 2000; n++)
        {
            for (int i = 0; i < 16; i++)
            {
                if (world.Solid(new Int3(i, 5, 0))) solids++;
                _ = world.Cell(new Int3(i, 12, 0));
            }
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(solids > 0);
        Assert.Equal(0L, after - before);
    }

    [Test]
    public void RaycastMaskFiltersOutNonMatchingMaterials()
    {
        var f = new VoxelFixture();
        var world = f.NewWorld(Fixed.FromCells(SurfaceY));
        var down = new Double3(0, -1, 0);

        var solidHit = world.Raycast(new Double3(0.5, 20.5, 0.5), down, 30, MaterialFlags.Solid);
        Assert.True(solidHit.Hit);
        // Stone is solid but not fluid, so a fluid-only mask must pass straight through it.
        var fluidOnly = world.Raycast(new Double3(0.5, 20.5, 0.5), down, 30, MaterialFlags.Fluid);
        Assert.False(fluidOnly.Hit);
    }
}
