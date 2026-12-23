using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>Rays, boxes and the ground of smooth land against a plain answer to "is this point solid".</summary>
public static class SmoothRayTests
{
    private const MaterialFlags Ground = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
    private const double Unit = SmoothLand.Unit;

    private sealed class Hills(MaterialId soil, MaterialId water, double rough) : IBaseField
    {
        public GeneratorKey Key => new("test:hills", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            double fast = (Hash64.Mix(Hash64.Mix(5, x), z) & 1023) / 1024.0;
            sample.Surface = new Fixed((int)Math.Floor(((Noise.Value2(9, x / 11.0, z / 11.0) * 9) + (fast * rough)) * Unit));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < sample.Surface.CeilCell ? soil : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => y < -1 && y >= sample.Surface.CeilCell - 1 ? water : default;
    }

    /// <summary>Hills with holes, blocks, stone and caves.</summary>
    private static VoxelWorld World(double rough)
    {
        var registry = new MaterialRegistry();
        MaterialId soil = registry.RegisterMaterial("test:soil", Ground | MaterialFlags.Layered | MaterialFlags.Smooth);
        MaterialId sand = registry.RegisterMaterial("test:sand", Ground | MaterialFlags.Layered);
        MaterialId stone = registry.RegisterMaterial("test:stone", Ground);
        MaterialId water = registry.RegisterMaterial("test:water", MaterialFlags.Fluid);
        BlockStateId plank = registry.RegisterBlockState("test:plank", stone);
        registry.Freeze();
        var world = new VoxelWorld(new WorldLayout(-32, 64), registry, new Hills(soil, water, rough));
        for (int i = 0; i < 500; i++)
        {
            ulong roll = Hash64.Mix(77, i);
            int x = (int)(roll % 40) - 20, z = (int)((roll >> 8) % 40) - 20;
            Assert.True(world.TryGetSurface(x, z, out Fixed top, out _));
            int y = ((top.Raw - 1) >> Fixed.Shift) - (int)((roll >> 16) % 3) + 1;
            switch ((roll >> 24) % 5)
            {
                case 0: world.SetBlock(new Int3(x, y, z), plank); break;
                case 1: world.SetSpan(new Int3(x, y - 1, z), stone, default); break;
                case 2: world.SetSurface(x, z, new Fixed(top.Raw + 90), sand); break;
                default: world.Excavate(new Int3(x, y - 1, z)); break;
            }
        }

        return world;
    }

    private static bool Smooth(VoxelWorld world, Int3 cell) => world.Cell(cell) is { Block.IsNone: true } info && world.Materials.IsSmooth(info.Material);

    private static bool IsSolid(VoxelWorld world, Double3 p)
    {
        Int3 cell = p.FloorToCell();
        CellInfo info = world.Cell(cell);
        if (Smooth(world, cell))
        {
            Int3 above = cell + Int3.UnitY;
            return Smooth(world, above) ? world.Cell(above).Fill == 0 || p.Y <= Surface(world, above, p) : p.Y <= Surface(world, cell, p);
        }

        if (world.Materials.HasCollision(info.Material)) return info.Fill == 0 || p.Y <= cell.Y + (info.Fill / Unit);
        Int3 below = cell - Int3.UnitY;
        return Smooth(world, below) && p.Y <= Surface(world, below, p);
    }

    private static double Surface(VoxelWorld world, Int3 cell, Double3 p) => cell.Y + (world.ShapeAt(cell).HeightAt(p.X - cell.X, p.Z - cell.Z) / Unit);

    private static double Roll(ulong seed, int i, double low, double high) => low + ((Hash64.Mix(seed, i) & 0xFFFFFF) / (double)0xFFFFFF * (high - low));

    [Test]
    public static void ARayStopsWhereTheLandBegins()
    {
        int hits = 0, slopes = 0, sides = 0, inside = 0, outOfCell = 0, misses = 0;
        foreach (double rough in new[] { 0.3, 0.9, 2.0 })
        {
            VoxelWorld world = World(rough);
            for (int i = 0; i < 3000; i++)
            {
                var origin = new Double3(Roll(1, i, -18, 18), Roll(2, i, -3, 12), Roll(3, i, -18, 18));
                var direction = new Double3(Roll(4, i, -1, 1), Roll(5, i, -1, 0.4), Roll(6, i, -1, 1)).Normalized();
                if (i % 10 == 0) direction = new Double3(0, -1, 0);
                RaycastHit hit = world.Raycast(origin, direction, 14, MaterialFlags.Solid);
                double end = hit.Hit ? hit.Distance - 1e-6 : 14;
                for (double t = 0; t < end; t += 1 / 64.0)
                {
                    Assert.False(IsSolid(world, origin + (direction * t)), $"ray {i}, rough {rough}: solid at {t}, hit at {hit.Distance}");
                }

                if (!hit.Hit)
                {
                    misses++;
                    continue;
                }

                hits++;
                Assert.True(IsSolid(world, origin + (direction * (hit.Distance + 1e-6))), $"ray {i}, rough {rough}: nothing at {hit.Distance}, {hit}");
                Assert.True((hit.Point - (origin + (direction * hit.Distance))).Length < 1e-12);
                Assert.True(world.Solid(hit.Cell), "the cell can be dug");
                if (hit.Distance == 0)
                {
                    inside++;
                    Assert.Equal(Int3.Zero, hit.Normal);
                    continue;
                }

                Assert.False(IsSolid(world, origin + (direction * Math.Max(0, hit.Distance - 1e-6))));
                Assert.True(Math.Abs(hit.SurfaceNormal.Length - 1) < 1e-9 && Double3.Dot(hit.SurfaceNormal, direction) < 0);
                if (hit.Normal.Y == 0) sides++;
                if (hit.Point.FloorToCell() != hit.Cell && hit.Normal.Y > 0) outOfCell++;
                if (hit.SurfaceNormal == hit.Normal.ToDouble3()) continue;
                slopes++;
                Assert.Equal(Int3.UnitY, hit.Normal);
                foreach (Double3 side in new[] { new Double3(1e-4, 0, 0), new Double3(0, 0, 1e-4) })
                {
                    Double3 near = hit.Point + side;
                    if (near.FloorToCell() is { } c && (c.X != hit.Cell.X || c.Z != hit.Cell.Z)) continue;
                    double along = -((hit.SurfaceNormal.X * side.X) + (hit.SurfaceNormal.Z * side.Z)) / hit.SurfaceNormal.Y;
                    double back = Surface(world, hit.Cell, near) - hit.Point.Y;
                    LandShape shape = world.ShapeAt(hit.Cell);
                    double fromDiagonal = shape.SplitsFromLowCorner ? near.X - hit.Cell.X - (near.Z - hit.Cell.Z) : near.X - hit.Cell.X + near.Z - hit.Cell.Z - 1;
                    if (Math.Abs(fromDiagonal) > 2e-4) Assert.True(Math.Abs(along - back) < 1e-9, $"normal {hit.SurfaceNormal} of ray {i}");
                }
            }
        }

        Assert.True(hits > 4000 && slopes > 800 && sides > 300 && inside > 100 && outOfCell > 100 && misses > 300,
            $"{hits} hits, {slopes} slopes, {sides} sides, {inside} inside, {outOfCell} out of the cell, {misses} misses");
    }

    [Test]
    public static void ARayInWaterMeetsTheSlopeOrTheWater()
    {
        VoxelWorld world = World(0.9);
        int water = 0, land = 0;
        for (int i = 0; i < 2000; i++)
        {
            var origin = new Double3(Roll(1, i, -60, 60), 12, Roll(3, i, -60, 60));
            var direction = new Double3(Roll(4, i, -1, 1), -1, Roll(6, i, -1, 1));
            RaycastHit solid = world.Raycast(origin, direction, 60, MaterialFlags.Solid), both = world.Raycast(origin, direction, 60, MaterialFlags.Solid | MaterialFlags.Fluid);
            Assert.True(both.Hit && both.Distance <= solid.Distance);
            if (world.Materials.IsSolid(both.Material))
            {
                land++;
                Assert.Equal(solid, both);
            }
            else
            {
                water++;
            }
        }

        Assert.True(land > 200, $"{land} land, {water} water");
    }

    [Test]
    public static void TheBoxOfAColumnEndsAtItsLowestCorner()
    {
        VoxelWorld world = World(0.9);
        var boxes = new List<Aabb>();
        int partial = 0;
        for (int i = 0; i < 3000; i++)
        {
            var corner = new Double3(Roll(11, i, -18, 18), Roll(12, i, -2, 9), Roll(13, i, -18, 18));
            var region = new Aabb(corner, corner + new Double3(0.6, Roll(14, i, 0.1, 3), 0.6));
            boxes.Clear();
            world.CollectCollisionBoxes(in region, boxes);
            int x = MathX.FloorToInt(corner.X), z = MathX.FloorToInt(corner.Z);
            for (int k = 0; k < 40; k++)
            {
                double y = region.Min.Y + ((region.Max.Y - region.Min.Y) * (k + 0.5) / 40);
                bool all = true, any = false; // over the column at this height
                foreach ((double cx, double cz) in new[] { (0.0, 0.0), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0) })
                {
                    bool solid = IsSolid(world, new Double3(x + 1e-9 + (cx * (1 - 2e-9)), y, z + 1e-9 + (cz * (1 - 2e-9))));
                    all &= solid;
                    any |= solid;
                }

                bool boxed = false;
                foreach (Aabb box in boxes) boxed |= box.Min.X == x && box.Min.Z == z && y > box.Min.Y && y < box.Max.Y;
                Assert.Equal(all, boxed, $"region {i}, column {x} {z}, height {y}");
                if (any && !all) partial++;
            }
        }

        Assert.True(partial > 300, partial + " between the corners");
    }
}
