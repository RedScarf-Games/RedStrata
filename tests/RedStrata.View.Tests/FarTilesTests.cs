using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

public sealed class FarTilesTests
{
    [Test]
    public void NoRayGetsThrough()
    {
        for (int seed = 0; seed < 4; seed++)
        {
            using var s = new FarStage(new FarTerrainOptions { Radius = 600, Detail = 1 + (seed * 0.5) }, seed);
            s.Near.Cover(0, 0, seed * 2, hole: seed == 3);
            s.Complete(new Double3(8, 0, 8));
            s.CheckClosed(300, 250, seed);
        }
    }

    [Test]
    public void NoRayGetsThroughWhileTilesAreReplaced()
    {
        for (int seed = 0; seed < 3; seed++)
        {
            // One tile per update, so that tiles of all resolutions stand side by side for a long time.
            using var s = new FarStage(new FarTerrainOptions { Radius = 700, UploadBytes = 0 }, seed);
            var focus = new Double3(-1000, 0, 500);
            var step = new Double3[] { new(90, 0, 0), new(37, 0, -61), new(-3, 0, 70) }[seed];
            s.Near.Cover(-63, 31, 3);
            s.Complete(focus);
            int mixed = 0;
            for (int i = 0; i < 12; i++)
            {
                focus += step;
                (int cx, int cz) = ((int)Math.Floor(focus.X / 16), (int)Math.Floor(focus.Z / 16));
                s.Near.Cover(cx, cz, 3);
                for (int n = 0; n < 1 + (i % 3); n++)
                {
                    s.Tiles.Update(focus);
                }

                s.CheckClosed(25, 200, i);
                mixed += s.Tiles.IsComplete ? 0 : 1;
            }

            Assert.True(mixed > 6, $"only {mixed} times unfinished");
            s.Complete(focus);
            s.CheckClosed(50, 250, seed);
        }
    }

    [Test]
    public void PlacesOfTheNearLandAreFreeAtAllHeights()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 500 }, 1);
        s.Complete(default);
        Assert.Equal(0, s.TrianglesOver(0, 0).Count(t => t.IsFloor));
        s.Near.Cover(0, 0, 5);
        s.Complete(default);
        ILookup<(int, int), bool> floors = s.FloorsByChunk();
        for (int cz = -7; cz <= 7; cz++)
        {
            for (int cx = -7; cx <= 7; cx++)
            {
                bool covered = Math.Max(Math.Abs(cx), Math.Abs(cz)) <= 5;
                Assert.True(floors[(cx, cz)].Any() && floors[(cx, cz)].All(f => f == covered), $"chunk {cx}, {cz}");
            }
        }
    }

    [Test]
    public void PlacesThatTheNearLandLeavesAreFilledAtOnce()
    {
        // Without any budget.
        using var s = new FarStage(new FarTerrainOptions { Radius = 500, UploadBytes = 0, UpdateMs = 0 }, 2);
        s.Near.Cover(0, 0, 6);
        s.Complete(default);
        s.Near.Cover(3, 2, 6);
        s.Tiles.Update(default);
        ILookup<(int, int), bool> floors = s.FloorsByChunk();
        for (int cz = -9; cz <= 9; cz++)
        {
            for (int cx = -9; cx <= 9; cx++)
            {
                bool covered = s.Near.IsShown(cx, cz);
                Assert.True(covered || (floors[(cx, cz)].Any() && !floors[(cx, cz)].Contains(true)), $"hole at chunk {cx}, {cz}");
            }
        }

        s.Near.Clear();
        s.Tiles.Update(default);
        Assert.Equal(0, s.Triangles().Count(t => t.IsFloor));
    }

    [Test]
    public void WhatTheNearLandLeavesNextIsFilledBefore()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 500, UploadBytes = 0 }, 13, edge: 1);
        s.Near.Cover(0, 0, 6);
        s.Complete(default);
        Double3 focus = default;
        for (int i = 1; i <= 12; i++)
        {
            (int cx, int cz) = (i, -i / 2);
            focus = new Double3(cx * 16, 0, cz * 16);
            s.Near.Cover(cx, cz, 6);
            long last = s.Tiles.UploadCount;
            s.Until(focus, () =>
            {
                Assert.InRange(s.Tiles.UploadCount - last, 0, 1);
                last = s.Tiles.UploadCount;
                return s.Tiles.IsComplete;
            });
        }

        Assert.Equal(0L, s.Tiles.UrgentCount);
        ILookup<(int, int), bool> floors = s.FloorsByChunk();
        for (int i = 0; i < 17 * 17; i++)
        {
            (int cx, int cz) = (12 - 8 + (i % 17), -6 - 8 + (i / 17));
            bool free = Math.Max(Math.Abs(cx - 12), Math.Abs(cz + 6)) <= 5;
            Assert.True(floors[(cx, cz)].Any() && floors[(cx, cz)].All(f => f == free), $"chunk {cx}, {cz}");
        }

        // Too far for that.
        s.Near.Cover(40, 0, 6);
        s.Tiles.Update(focus);
        Assert.True(s.Tiles.UrgentCount > 0);
    }

    [Test]
    public void TilesThatWereNotShownYetHaveNoHoleEither()
    {
        // The near land goes while some of four finer tiles are ready, but the coarse one is still shown.
        for (int updates = 1; updates < 40; updates += 2)
        {
            using var s = new FarStage(new FarTerrainOptions { Radius = 600, UploadBytes = 0, UpdateMs = 0 }, updates);
            s.Near.Cover(20, 0, 4);
            s.Complete(default);
            var focus = new Double3(320, 0, 0);
            long end = s.Tiles.UploadCount + updates;
            s.Until(focus, () => s.Tiles.UploadCount >= end || s.Tiles.IsComplete);

            s.Near.Clear();
            s.Until(focus, () =>
            {
                Assert.True(s.Tiles.Shown.All(t => !t.Cut.AsSpan().ContainsAnyExcept(0u)), $"a hole after {updates} uploads"); // the triangles take long
                return s.Tiles.IsComplete;
            });
        }
    }

    [Test]
    public void ConstantEditsHoldUpNothingElse()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 500, UploadBytes = 0, UpdateMs = 0 }, 11, workers: 1);
        s.Near.Cover(0, 0, 2);
        Until(() => s.Tiles.Shown.Count == s.Tiles.WantedCount);
        s.Near.Cover(12, 0, 1);
        s.Field.Raised = (-200, 100);
        s.Tiles.Invalidate(-200, 100);
        Until(() => s.TrianglesOver(12, 0).All(t => t.IsFloor) && s.Triangles().Any(t => Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)) > 120));

        void Until(Func<bool> done) => s.Until(default, () =>
        {
            s.Tiles.Invalidate(0, 0);
            return done();
        });
    }

    [Test]
    public void HeightsAreThoseOfTheNearLand()
    {
        foreach (bool stepped in new[] { false, true })
        {
            using var s = new ViewStage(stepped: stepped);
            var samples = new FarSamples();
            samples.Fill(new FarSource(s.Field, ViewStage.Layout, s.Materials, s.Looks.Appearance), -20, -9, 1, static () => false);
            int water = 0, parts = 0;
            for (int j = 0; j <= 32; j++)
            {
                for (int i = 0; i <= 32; i++)
                {
                    int y = 31;
                    CellInfo cell;
                    while ((cell = s.Voxels.Cell(new Int3(i - 20, y, j - 9))).Material.IsAir && cell.Fluid.IsAir)
                    {
                        y--;
                    }

                    Assert.Equal((y * 256) + (cell.Fill == 0 ? 256 : cell.Fill), samples.Height(i, j), $"{i}, {j}");
                    Assert.Equal(s.Looks.Appearance(cell), samples.Look(i, j));
                    water += cell.Fluid.IsAir ? 0 : 1;
                    parts += cell.Fill == 0 ? 0 : 1;
                }
            }

            Assert.True(water > 20 && parts > 100 == stepped, $"{water} with water, {parts} with a part of a cell");
        }
    }

    [Test]
    public void PointsOnSmoothLandLieOnTheCornersOfTheNearLand()
    {
        using var s = new ViewStage(smooth: true);
        var source = new FarSource(s.Field, ViewStage.Layout, s.Materials, s.Looks.Appearance);
        var samples = new FarSamples();
        foreach (int spacing in new[] { 2, 4, 8 })
        {
            samples.Fill(source, -64, -64, spacing, static () => false);
            int between = 0;
            for (int i = 0; i < FarSamples.Points * FarSamples.Points; i++)
            {
                (int x, int z) = ((i % FarSamples.Points * spacing) - 64, (i / FarSamples.Points * spacing) - 64);
                Assert.True(s.Voxels.TryGetSurface(x, z, out Fixed top, out _));
                if (samples.Look(i % FarSamples.Points, i / FarSamples.Points).Mode != VoxelRenderMode.Surface)
                {
                    continue; // water
                }

                LandShape shape = s.Voxels.ShapeAt(new Int3(x, top.CeilCell - 1, z));
                Assert.Equal(((top.CeilCell - 1) * 256) + shape.H00, samples.Height(i % FarSamples.Points, i / FarSamples.Points), $"{x}, {z}");
                between += shape.H00 == top.Raw - ((top.CeilCell - 1) * 256) ? 0 : 1;
            }

            Assert.True(between > 200, $"{between}");
        }
    }

    [Test]
    public void ThinSoilOnRockHasTheCornersOfTheNearLand()
    {
        // One cell of soil. A corner does not sink into the rock under it, and with caves in the rock the columns are different again.
        var materials = new MaterialRegistry();
        MaterialId soil = materials.RegisterMaterial("t:soil", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Layered | MaterialFlags.Smooth);
        MaterialId rock = materials.RegisterMaterial("t:rock", MaterialFlags.Solid | MaterialFlags.Opaque);
        materials.Freeze();
        var layout = new WorldLayout(-32, 32);
        var field = new ThinSoil(soil, rock);
        var voxels = new VoxelWorld(layout, materials, field);
        var samples = new FarSamples();
        samples.Fill(new FarSource(field, layout, materials, BlockLooks.FromColors(materials, [0, 1, 2]).Appearance), -32, -32, 2, static () => false);
        int kept = 0;
        for (int i = 0; i < FarSamples.Points * FarSamples.Points; i++)
        {
            (int x, int z) = ((i % FarSamples.Points * 2) - 32, (i / FarSamples.Points * 2) - 32);
            Assert.True(voxels.TryGetSurface(x, z, out Fixed top, out _));
            LandShape shape = voxels.ShapeAt(new Int3(x, top.CeilCell - 1, z));
            Assert.Equal(((top.CeilCell - 1) * 256) + shape.H00, samples.Height(i % FarSamples.Points, i / FarSamples.Points), $"{x}, {z}");
            kept += shape.H00 == 0 ? 1 : 0;
        }

        Assert.True(kept > 10, $"{kept} corners stay above the rock");
    }

    private sealed class ThinSoil(MaterialId soil, MaterialId rock) : IBaseField
    {
        public GeneratorKey Key => new("test:thin", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            sample.Surface = new Fixed(900 + (((x * 37) ^ (z * 59)) & 255));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample)
        {
            int top = sample.Surface.CeilCell - 1;
            return y > top || (y == top - 1 && (x & 7) == 3) ? default : y == top ? soil : rock;
        }

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }

    [Test]
    public void NothingHappensWhileNothingChanges()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 500 }, 3);
        s.Near.Cover(0, 0, 4);
        s.Complete(default);
        long uploads = s.Tiles.UploadCount, version = s.Tiles.ShownVersion;
        int samples = s.Field.Samples;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            s.Tiles.Update(new Double3(i & 15, 5, -(i & 7)));
        }

        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal((uploads, version, samples), (s.Tiles.UploadCount, s.Tiles.ShownVersion, s.Field.Samples));
    }

    [Test]
    public void UploadsKeepToTheBudget()
    {
        const int Budget = 200_000, Tile = 90_000;
        using var s = new FarStage(new FarTerrainOptions { Radius = 1000, UploadBytes = Budget, UpdateMs = 1000 }, 4);
        long last = 0, most = 0;
        s.Until(default, () =>
        {
            most = Math.Max(most, s.Tiles.UploadedBytes - last);
            last = s.Tiles.UploadedBytes;
            Thread.Sleep(1);
            return s.Tiles.IsComplete;
        });
        Assert.InRange(most, Tile, Budget + Tile);
        Assert.Equal(s.Tiles.Shown.Sum(t => (long)((FakeMesh)t.Mesh!).Vertices.Length * SurfaceVertex.Bytes), s.Tiles.MeshBytes);
    }

    [Test]
    public void InvalidateSamplesTheTilesOfAColumnAgain()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 500 }, 5);
        s.Complete(default);
        long uploads = s.Tiles.UploadCount;
        s.Field.Raised = (100, -40);
        s.Tiles.Invalidate(100, -40);
        Assert.False(s.Tiles.IsComplete);
        Assert.False(HasPeak());
        s.Complete(default);
        Assert.True(HasPeak());
        Assert.InRange(s.Tiles.UploadCount - uploads, 1, 4);

        // At a corner of four tiles, where each has the point or needs it for a normal.
        uploads = s.Tiles.UploadCount;
        s.Tiles.Invalidate(0, 0);
        s.Complete(default);
        Assert.Equal(4L, s.Tiles.UploadCount - uploads);

        // The last column that the tile from 0 to 64 needs, for the normals at its edge.
        uploads = s.Tiles.UploadCount;
        FarTile first = s.Tiles.Shown.Single(t => t is { Level: 0, X: 0, Z: 0 });
        long version = first.Version;
        s.Tiles.Invalidate(66, 66);
        Assert.Equal(version + 1, first.Version);
        s.Tiles.Invalidate(67, 30);
        Assert.Equal(version + 1, first.Version);

        // And the first one, which smooth land reads for the normals at the other edge.
        s.Tiles.Invalidate(-3, 30);
        Assert.Equal(version + 2, first.Version);
        s.Tiles.Invalidate(-4, 30);
        Assert.Equal(version + 2, first.Version);
        s.Complete(default);

        // Edits come faster than samples, and still something new is shown.
        uploads = s.Tiles.UploadCount;
        s.Until(default, () =>
        {
            s.Tiles.Invalidate(100, -40);
            return s.Tiles.UploadCount > uploads + 3;
        });
        s.Tiles.Invalidate(int.MaxValue, int.MinValue);
        s.Complete(default);

        bool HasPeak() => s.Triangles().Any(t => Math.Max(t.A.Y, Math.Max(t.B.Y, t.C.Y)) > 120);
    }

    [Test]
    public void FailingFieldLeavesTheOtherTiles()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 500 }, 6);
        s.Field.Broken = true;
        s.Until(default, () => !s.Log.Lines.IsEmpty && s.Tiles.Shown.Count > 10 && s.Tiles.Shown.Count == s.Tiles.WantedCount - 1);
        Assert.False(s.Tiles.IsComplete);
        Assert.Equal(1, s.Log.Lines.Count);
        s.Field.Broken = false;
        s.Complete(default); // after a second
        s.CheckClosed(50, 200, 6);
    }

    [Test]
    public void NoSampleRunsAfterDispose()
    {
        for (int i = 0; i < 5; i++)
        {
            var s = new FarStage(new FarTerrainOptions { Radius = 2000 }, 7);
            for (int n = 0; n < 1 + (i * 20); n++)
            {
                s.Tiles.Update(new Double3(n * 40, 0, 0));
            }

            s.Tiles.Dispose();
            int samples = s.Field.Samples;
            Thread.Sleep(5);
            Assert.Equal(samples, s.Field.Samples);
            Assert.Equal((0L, 0), (s.Tiles.MeshBytes, s.Tiles.Shown.Count));
            Assert.Equal(0, s.OpenMeshes);
            s.Tiles.Dispose();
            Assert.Throws<ObjectDisposedException>(() => s.Tiles.Update(default));
            s.Dispose();
        }
    }

    [Test]
    public void OddPlacesAreHarmless()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 300 }, 8);
        s.Tiles.Update(new Double3(double.NaN, 0, 0));
        s.Tiles.Update(new Double3(0, 0, double.PositiveInfinity));
        Assert.Equal(0, s.Tiles.WantedCount);
        foreach (Double3 focus in new Double3[]
        {
            new(-30_000_000, 0, 30_000_000), new(int.MaxValue, 0, int.MinValue), new(1e300, 0, -1e300), new(-1e12, 1e9, 1e12), new(-0.5, 0, -0.5),
        })
        {
            s.Complete(focus);
            Double3 at = s.Tiles.Center;
            Assert.True(Math.Abs(at.X) < int.MaxValue && Math.Abs(at.Z) < int.MaxValue);
            Assert.True(Math.Abs(focus.X) > int.MaxValue - 5000L || (at - focus).Length <= 2 * FarTiles.Step);
            s.CheckClosed(20, 150, 1);
            s.Tiles.Update(new Double3(double.NaN, 0, 0));
            Assert.True(s.Tiles.IsComplete);
        }
    }

    [Test]
    public void TallWorldsFit()
    {
        foreach (WorldLayout layout in new WorldLayout[] { new(-16, 16), new(-64, 192), new(-1024, 3072), new(-16384, 16384) })
        {
            using var s = new FarStage(new FarTerrainOptions { Radius = 300 }, 9, layout);
            s.Complete(default);
            s.CheckClosed(20, 100, 9);
            double most = s.Triangles().Max(t => t.A.Y), least = s.Triangles().Min(t => t.B.Y);
            Assert.True(least == layout.MinY && most <= layout.MaxY && most > (layout.MaxY * 0.8) - 1, $"{least} to {most} in {layout}");
        }
    }

    [Test]
    public void OpenShaftsHaveABottom()
    {
        var layout = new WorldLayout(-1024, 3072);
        using var s = new FarStage(new FarTerrainOptions { Radius = 300 }, 12, layout);
        s.Field.SolidBelow = -300;
        s.Complete(default);
        s.CheckClosed(20, 100, 12);
        double[] heights = s.Triangles().Where(t => t.A.Y != layout.MinY).Select(t => t.A.Y).ToArray();
        Assert.True(heights.All(y => y <= -300) && heights.Count(y => y == -300) > 1000, $"up to {heights.Max()}");
    }

    [Test]
    public void IslandsHaveSkyBetweenThem()
    {
        using var s = new FarStage(new FarTerrainOptions { Radius = 300 }, 10);
        s.Field.Islands = true;
        s.Near.Cover(0, 0, 3);
        s.Complete(default);
        Assert.Equal(0, s.TrianglesOver(1, 0).Count(), "nothing between two islands, and no floor either");
        Assert.True(s.TrianglesOver(12, 0).Any(t => !t.IsFloor));
    }

    [Test]
    public void HoleIsWhereTheViewShowsAllSections()
    {
        using var s = new ViewStage(stepped: true);
        s.Open(s.Dark);
        var meshes = new List<FakeMesh>();
        var options = new FarTerrainOptions { Radius = 300 };
        using var tiles = new FarTiles(() => new FakeMesh(meshes), s.View, new FarSource(s.Field, ViewStage.Layout, s.Materials, s.Dark.Appearance), s.Jobs, options);
        s.View.Update(s.Eye);
        s.Until(() =>
        {
            tiles.Update(s.Eye);
            return s.View.IsComplete && tiles.IsComplete;
        });
        Check(0, 0);

        // While moving, no place is without land after any update.
        for (int i = 0; i < 40; i++)
        {
            s.Eye += new Double3(9, 0, 4);
            s.Step(s.Eye);
            tiles.Update(s.Eye);
            foreach (FarTriangle t in FarTriangle.Of(tiles.Shown).Where(t => t.IsFloor(ViewStage.Layout)))
            {
                Double3 middle = (t.A + t.B + t.C) * (1.0 / 3);
                Assert.True(((INearLand)s.View).IsShown((int)Math.Floor(middle.X / 16), (int)Math.Floor(middle.Z / 16)), $"hole at {middle}");
            }
        }

        s.Until(() =>
        {
            tiles.Update(s.Eye);
            return s.View.IsComplete && tiles.IsComplete;
        });
        Check(360 / 16, 168 / 16);

        // Columns that the view keeps for a while behind the viewer are covered too.
        s.Eye += new Double3(16, 0, 0);
        s.Until(() =>
        {
            s.View.Update(s.Eye);
            tiles.Update(s.Eye);
            return s.View.IsComplete && tiles.IsComplete;
        });
        Assert.True(((INearLand)s.View).IsShown((360 / 16) - 2, 168 / 16));
        Check((360 / 16) + 1, 168 / 16);

        // A lost context takes the near land away.
        s.Sink.Lose();
        s.View.Update(s.Eye);
        tiles.Update(s.Eye);
        Assert.True(FarTriangle.Of(tiles.Shown).Where(t => t.IsFloor(ViewStage.Layout)).All(IsShown));
        s.View.Dispose();
        tiles.Update(s.Eye);
        Assert.True(FarTriangle.Of(tiles.Shown).All(t => !t.IsFloor(ViewStage.Layout)));

        void Check(int cx, int cz)
        {
            // Without those that go with the next chunk that the viewer passes.
            int shown = 0, radius = ((INearLand)s.View).LastingRadius, width = (2 * radius) + 1;
            for (int i = 0; i < width * width; i++)
            {
                shown += ((INearLand)s.View).IsShown(cx - radius + (i % width), cz - radius + (i / width)) ? 1 : 0;
            }

            List<FarTriangle> floors = FarTriangle.Of(tiles.Shown).Where(t => t.IsFloor(ViewStage.Layout)).ToList();
            Assert.True(shown >= 25 && floors.All(IsShown));
            Assert.Equal(shown * 256.0, floors.Sum(t => t.AreaFromAbove));
        }

        bool IsShown(FarTriangle t)
        {
            Double3 middle = (t.A + t.B + t.C) * (1.0 / 3);
            return ((INearLand)s.View).IsShown((int)Math.Floor(middle.X / 16), (int)Math.Floor(middle.Z / 16));
        }
    }

    [Test]
    public void FarOptionsAreChecked()
    {
        foreach (FarTerrainOptions bad in new FarTerrainOptions[]
        {
            new() { Radius = 255 }, new() { Radius = 16385 }, new() { Radius = double.NaN }, new() { Detail = 0.9 }, new() { Detail = 4.1 },
            new() { UpdateMs = -1 }, new() { UpdateMs = double.NaN }, new() { UploadBytes = -1 },
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(bad.Validate);
        }

        new FarTerrainOptions { Radius = 16384, Detail = 4, UpdateMs = 0, UploadBytes = 0 }.Validate();
    }
}

/// <summary>A triangle of far land in the world.</summary>
internal readonly record struct FarTriangle(Double3 A, Double3 B, Double3 C)
{
    public double AreaFromAbove => Math.Abs(((B.X - A.X) * (C.Z - A.Z)) - ((B.Z - A.Z) * (C.X - A.X))) / 2;

    public bool IsFloor(WorldLayout layout) => A.Y == layout.MinY && B.Y == layout.MinY && C.Y == layout.MinY;

    public static IEnumerable<FarTriangle> Of(IEnumerable<FarTile> tiles)
    {
        foreach (FarTile tile in tiles)
        {
            var mesh = (FakeMesh)tile.Mesh!;
            for (int i = 0; i < mesh.Vertices.Length; i += 4)
            {
                yield return new FarTriangle(mesh.At(i), mesh.At(i + 1), mesh.At(i + 2));
                yield return new FarTriangle(mesh.At(i), mesh.At(i + 2), mesh.At(i + 3));
            }
        }
    }

    /// <summary>Chunks that the triangle may touch, seen from above, if it were this much larger on each side.</summary>
    public IEnumerable<(int X, int Z)> Chunks(double more = 0.01)
    {
        int x0 = ToChunk(Math.Min(A.X, Math.Min(B.X, C.X)) - more), x1 = ToChunk(Math.Max(A.X, Math.Max(B.X, C.X)) + more);
        int z0 = ToChunk(Math.Min(A.Z, Math.Min(B.Z, C.Z)) - more), z1 = ToChunk(Math.Max(A.Z, Math.Max(B.Z, C.Z)) + more);
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                yield return (x, z);
            }
        }

        static int ToChunk(double v) => (int)Math.Floor(v / 16);
    }

    /// <summary>Distance along a ray, or infinity.</summary>
    public double Hit(Double3 from, Double3 way, out bool front)
    {
        Double3 ab = B - A, ac = C - A, p = Double3.Cross(way, ac);
        double det = Double3.Dot(ab, p);
        front = det > 0;
        if (det == 0)
        {
            return double.PositiveInfinity;
        }

        Double3 s = from - A, q = Double3.Cross(s, ab);
        double u = Double3.Dot(s, p) / det, v = Double3.Dot(way, q) / det, t = Double3.Dot(ac, q) / det;
        return u >= 0 && v >= 0 && u + v <= 1 && t > 0 ? t : double.PositiveInfinity;
    }
}

internal sealed class FakeMesh : IFarMesh
{
    private readonly List<FakeMesh> _open;
    private Double3 _origin;
    private double _scale;

    public FakeMesh(List<FakeMesh> open)
    {
        _open = open;
        open.Add(this);
    }

    public SurfaceVertex[] Vertices { get; private set; } = [];

    public Double3 At(int i) => _origin + (new Double3(Vertices[i].X, Vertices[i].Y, Vertices[i].Z) * (_scale / SurfaceVertex.UnitsPerMetre));

    public void SetData(Double3 origin, double scale, ReadOnlySpan<byte> vertices)
    {
        Assert.True(vertices.Length % 64 == 0 && scale is >= 1 and <= 256 && double.IsFinite(origin.LengthSquared));
        (_origin, _scale, Vertices) = (origin, scale, MemoryMarshal.Cast<byte, SurfaceVertex>(vertices).ToArray());
    }

    public void Dispose() => Assert.True(_open.Remove(this), "disposed twice");
}

internal sealed class FakeNear : INearLand
{
    private readonly HashSet<(int, int)> _shown = new();

    public long CoverVersion { get; private set; }

    public (int X, int Z) CoverCenter { get; private set; }

    public int LoadRadius { get; private set; } = -1;

    public int LastingRadius => LoadRadius < 0 ? -1 : LoadRadius - Edge;

    /// <summary>Chunks at the edge that go with the next move.</summary>
    public int Edge { get; init; }

    public bool IsShown(int cx, int cz) => _shown.Contains((cx, cz));

    public void Cover(int cx, int cz, int radius, bool hole = false)
    {
        Clear();
        (CoverCenter, LoadRadius) = ((cx, cz), radius);
        for (int i = 0; i < ((2 * radius) + 1) * ((2 * radius) + 1); i++)
        {
            (int x, int z) = (cx - radius + (i % ((2 * radius) + 1)), cz - radius + (i / ((2 * radius) + 1)));
            if (!hole || (x + (3 * z)) % 5 != 0)
            {
                _shown.Add((x, z));
            }
        }
    }

    public void Clear()
    {
        _shown.Clear();
        LoadRadius = -1;
        CoverVersion++;
    }
}

/// <summary>Heights without any relation from column to column, which is the worst case for the seams.</summary>
internal sealed class WildField(int seed, WorldLayout layout, MaterialId soil, MaterialId water) : IBaseField
{
    private int _samples;

    public int Samples => Volatile.Read(ref _samples);

    public volatile bool Broken, Islands;

    public (int X, int Z)? Raised { get; set; }

    /// <summary>Open shafts everywhere down to this height, though the surface says otherwise.</summary>
    public int SolidBelow { get; set; } = int.MaxValue;

    public GeneratorKey Key => new("test:wild", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        Interlocked.Increment(ref _samples);
        if (Broken && x is >= 70 and < 80 && z is >= 70 and < 80)
        {
            throw new InvalidOperationException("test");
        }

        sample.Clear();
        uint n = unchecked((uint)((x * 73856093) ^ (z * 83492791) ^ (seed * 19349663)) * 2654435761u) >> 8;
        int low = (int)(layout.MinY * 0.7), range = (int)((layout.MaxY * 0.85) - low);
        sample.Surface = Islands && ((x >> 6) & 1) == 0 ? Fixed.FromCells(layout.MinY) : new Fixed((low * 256) + (int)(n % ((uint)range * 256)));
        sample.FluidSurface = Islands ? Fixed.FromCells(layout.MinY) : Fixed.FromCells(low / 2);
        if (Raised == (x, z))
        {
            sample.Surface = Fixed.FromCells(layout.MaxY);
        }
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < SolidBelow && y <= sample.Surface.FloorCell && !(y == sample.Surface.FloorCell && (byte)sample.Surface.Raw == 0) ? soil : default;

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => y < sample.FluidSurface.CeilCell ? water : default;
}

/// <summary>Far tiles without GL over a wild field.</summary>
internal sealed class FarStage : IDisposable
{
    private readonly List<FakeMesh> _meshes = new();
    private readonly JobScheduler _jobs;
    private readonly WorldLayout _layout;

    public FarStage(FarTerrainOptions options, int seed, WorldLayout? layout = null, int workers = 3, int edge = 0)
    {
        Near = new FakeNear { Edge = edge };
        _jobs = new JobScheduler(workers);
        _layout = layout ?? new WorldLayout(-64, 128);
        var materials = new MaterialRegistry();
        MaterialId soil = materials.RegisterMaterial("t:soil", MaterialFlags.Solid | MaterialFlags.Layered);
        MaterialId water = materials.RegisterMaterial("t:water", MaterialFlags.Fluid);
        Field = new WildField(seed, _layout, soil, water);
        BlockLooks looks = BlockLooks.FromColors(materials, [0, 0x806040, 0x3060C0]);
        Tiles = new FarTiles(() => new FakeMesh(_meshes), Near, new FarSource(Field, _layout, materials, looks.Appearance), _jobs,
            options with { Logger = new Logger(Log, "far") });
    }

    public WildField Field { get; }

    public FakeNear Near { get; }

    public FarTiles Tiles { get; }

    public ListLog Log { get; } = new();

    public int OpenMeshes => _meshes.Count;

    public void Until(Double3 focus, Func<bool> done)
    {
        long start = Stopwatch.GetTimestamp();
        do
        {
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, $"not done: {Tiles.Shown.Count} tiles");
            Tiles.Update(focus);
            Thread.Yield();
        }
        while (!done());
    }

    public void Complete(Double3 focus) => Until(focus, () => Tiles.IsComplete);

    public IEnumerable<(Double3 A, Double3 B, Double3 C, bool IsFloor)> Triangles() =>
        FarTriangle.Of(Tiles.Shown).Select(t => (t.A, t.B, t.C, t.IsFloor(_layout)));

    /// <summary>For each chunk the triangles with a part of their area over or under it: whether they are a floor.</summary>
    public ILookup<(int, int), bool> FloorsByChunk() => FarTriangle.Of(Tiles.Shown).Where(t => t.AreaFromAbove > 0)
        .SelectMany(t => t.Chunks(-0.01).Select(c => (Chunk: c, IsFloor: t.IsFloor(_layout)))).ToLookup(p => p.Chunk, p => p.IsFloor);

    /// <summary>Those with a part of their area over or under a chunk.</summary>
    public IEnumerable<(FarTriangle Triangle, bool IsFloor)> TrianglesOver(int cx, int cz)
    {
        double x0 = cx * 16, z0 = cz * 16;
        foreach (FarTriangle t in FarTriangle.Of(Tiles.Shown))
        {
            double minX = Math.Min(t.A.X, Math.Min(t.B.X, t.C.X)), maxX = Math.Max(t.A.X, Math.Max(t.B.X, t.C.X));
            double minZ = Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z)), maxZ = Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z));
            if (t.AreaFromAbove > 0 && minX < x0 + 16 && maxX > x0 && minZ < z0 + 16 && maxZ > z0)
            {
                yield return (t, t.IsFloor(_layout));
            }
        }
    }

    /// <summary>
    /// The land is a closed surface: what a ray from above meets first is always a front, and a ray straight down meets one front only.
    /// Many rays aim at the edges of tiles and of the near land.
    /// </summary>
    public void CheckClosed(int rays, double radius, int seed)
    {
        // By chunk columns, so that a ray looks at few of them.
        ILookup<(int, int), FarTriangle> all = FarTriangle.Of(Tiles.Shown).SelectMany(t => t.Chunks().Select(c => (c, t))).ToLookup(p => p.c, p => p.t);
        var passed = new HashSet<FarTriangle>();
        var random = new Random(seed);
        Double3 center = Tiles.Center;
        for (int n = 0; n < rays; n++)
        {
            double x = center.X + ((random.NextDouble() - 0.5) * 2 * radius), z = center.Z + ((random.NextDouble() - 0.5) * 2 * radius);
            if (n % 3 != 0)
            {
                x = (Math.Floor(x / 16) * 16) + ((random.NextDouble() - 0.5) * 0.02);
            }

            double height = _layout.Height, steep = n % 4 == 0 ? 0 : random.NextDouble() * Math.Min(1, 100 / height), turn = random.NextDouble() * 2 * Math.PI;
            var to = new Double3(x, _layout.MinY + (random.NextDouble() * height * 0.6), z);
            var way = new Double3(steep * Math.Cos(turn), -1, steep * Math.Sin(turn));
            Double3 from = to - (way * (_layout.MaxY + 1 - to.Y));
            double nearest = double.PositiveInfinity;
            bool first = false;
            int fronts = 0;
            passed.Clear();
            Double3 end = to + (way * (to.Y - _layout.MinY));
            foreach ((int, int) chunk in new FarTriangle(from, end, end).Chunks())
            {
                passed.UnionWith(all[chunk]);
            }

            foreach (FarTriangle t in passed)
            {
                double distance = t.Hit(from, way, out bool front);
                fronts += double.IsFinite(distance) && front ? 1 : 0;
                if (distance < nearest)
                {
                    (nearest, first) = (distance, front);
                }
            }

            Assert.True(first, $"ray {n} to {to}, way {way}: {(double.IsFinite(nearest) ? "a back" : "nothing")} after {nearest}");
            Assert.True(steep != 0 || fronts == 1, $"{fronts} times land at {to}");
        }
    }

    public void Dispose()
    {
        Tiles.Dispose();
        _jobs.Dispose();
    }
}
