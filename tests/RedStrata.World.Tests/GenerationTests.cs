using System;
using System.Collections.Generic;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Generation.Reference;

namespace RedStrata.World.Tests;

/// <summary>Constant-output field used by graph and zone tests.</summary>
internal sealed class GenerationConstField(string name, ushort material) : IBaseField
{
    public GeneratorKey Key { get; } = new(name, 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        sample.Surface = Fixed.FromMetres(10);
        sample.FluidSurface = Fixed.FromMetres(0);
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => new(material);

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
}

/// <summary>Trivial stage used to build graphs in tests.</summary>
internal sealed class GenerationStubColumn(string name, string[]? requires, int radius = 0, List<string>? log = null) : IColumnStage
{
    public string Name { get; } = name;
    public int Radius { get; } = radius;
    public string[] Requires { get; } = requires ?? Array.Empty<string>();

    public void Apply(int x, int z, ref ColumnSample sample, StageContext context) => log?.Add(Name);
}

internal sealed class GenerationStubMaterial : IMaterialStage
{
    public string Name => "stub-material";
    public int Radius => 0;

    public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
    {
        material = new MaterialId(1);
        return true;
    }
}

internal static class GenerationSupport
{
    public static GeneratedField BuildHills(ulong seed)
    {
        return GenerationGraph.Create(new HillsGenerator(), seed, WorldLayout.Standard, new MaterialRegistry());
    }

    /// <summary>Surface raw heights for a rectangle, row-major over x then z.</summary>
    public static int[] SurfaceRaw(IBaseField field, int x0, int z0, int size)
    {
        var result = new int[size * size];
        var sample = new ColumnSample();
        for (int dz = 0; dz < size; dz++)
        {
            for (int dx = 0; dx < size; dx++)
            {
                field.SampleColumn(x0 + dx, z0 + dz, ref sample);
                result[dz * size + dx] = sample.Surface.Raw;
            }
        }
        return result;
    }
}

public sealed class GenerationDeterminismTests
{
    [Test]
    public void SameSeedProducesIdenticalSamples()
    {
        var a = GenerationSupport.BuildHills(777);
        var b = GenerationSupport.BuildHills(777);
        Assert.SequenceEqual(GenerationSupport.SurfaceRaw(a, -300, -300, 96), GenerationSupport.SurfaceRaw(b, -300, -300, 96));
    }

    [Test]
    public void DifferentSeedsProduceDifferentTerrain()
    {
        var a = GenerationSupport.SurfaceRaw(GenerationSupport.BuildHills(1), 0, 0, 64);
        var b = GenerationSupport.SurfaceRaw(GenerationSupport.BuildHills(2), 0, 0, 64);
        bool differs = false;
        for (int i = 0; i < a.Length && !differs; i++)
        {
            differs = a[i] != b[i];
        }
        Assert.True(differs);
    }

    [Test]
    public void SamplesAtFourHundredKilometresAreFiniteAndSane()
    {
        var field = GenerationSupport.BuildHills(42);
        var layout = WorldLayout.Standard;
        int[] coords = { -400_000, 400_000 };
        var sample = new ColumnSample();
        foreach (int x in coords)
        {
            foreach (int z in coords)
            {
                field.SampleColumn(x, z, ref sample);
                double surface = sample.Surface.Metres;
                double fluid = sample.FluidSurface.Metres;
                Assert.True(double.IsFinite(surface) && double.IsFinite(fluid));
                Assert.InRange(surface, layout.MinY, layout.MaxY);
                Assert.InRange(fluid, layout.MinY, layout.MaxY);
            }
        }
    }

    [Test]
    public void CavitiesAreSortedWithinLimitsAndInsideTerrain()
    {
        var field = GenerationSupport.BuildHills(9001);
        var sample = new ColumnSample();
        for (int x = -40; x < 40; x++)
        {
            for (int z = -40; z < 40; z++)
            {
                field.SampleColumn(x, z, ref sample);
                Assert.InRange(sample.CavityCount, 0, ColumnSample.MaxCavities);
                int floor = sample.Surface.FloorCell;
                for (int i = 0; i < sample.CavityCount; i++)
                {
                    Cavity c = sample.GetCavity(i);
                    Assert.True(c.Top > c.Bottom);
                    Assert.True(c.Top <= floor);
                    if (i > 0)
                    {
                        Assert.True(sample.GetCavity(i - 1).Bottom < c.Bottom);
                        Assert.True(sample.GetCavity(i - 1).Top <= c.Bottom);
                    }
                }
            }
        }
    }

    [Test]
    public void ConcurrentSamplingMatchesSingleThreaded()
    {
        var field = GenerationSupport.BuildHills(555);
        const int count = 3000;
        var xs = new int[count];
        var zs = new int[count];
        for (int i = 0; i < count; i++)
        {
            xs[i] = (int)(Hash64.Mix(1, i) % 2000UL) - 1000;
            zs[i] = (int)(Hash64.Mix(2, i) % 2000UL) - 1000;
        }

        var expected = new int[count];
        var materialsExpected = new ushort[count];
        var sample = new ColumnSample();
        for (int i = 0; i < count; i++)
        {
            field.SampleColumn(xs[i], zs[i], ref sample);
            expected[i] = sample.Surface.Raw;
            materialsExpected[i] = field.MaterialAt(xs[i], sample.Surface.FloorCell, zs[i], in sample).Value;
        }

        var actual = new int[count];
        var actualMaterials = new ushort[count];
        var threads = new Thread[4];
        for (int t = 0; t < threads.Length; t++)
        {
            int start = t;
            threads[t] = new Thread(() =>
            {
                var local = new ColumnSample();
                for (int i = count - 1 - start; i >= 0; i -= threads.Length)
                {
                    field.SampleColumn(xs[i], zs[i], ref local);
                    actual[i] = local.Surface.Raw;
                    actualMaterials[i] = field.MaterialAt(xs[i], local.Surface.FloorCell, zs[i], in local).Value;
                }
            });
        }
        foreach (Thread thread in threads)
        {
            thread.Start();
        }
        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        Assert.SequenceEqual(expected, actual);
        Assert.SequenceEqual(materialsExpected, actualMaterials);
    }
}

public sealed class GenerationGraphTests
{
    [Test]
    public void ColumnStagesRunInDependencyOrderWithRegistrationTieBreak()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:order", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", new[] { "B" }))
            .AddColumn(new GenerationStubColumn("B", null))
            .AddColumn(new GenerationStubColumn("C", null))
            .AddMaterial(new GenerationStubMaterial());
        Assert.SequenceEqual(new[] { "B", "A", "C" }, graph.Validate());
    }

    [Test]
    public void RequiresMissingMaterialStageFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:nomat", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", null));
        Assert.Throws<GenerationGraphException>(() => graph.Validate());
    }

    [Test]
    public void DuplicateNameFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:dup", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", null))
            .AddColumn(new GenerationStubColumn("A", null))
            .AddMaterial(new GenerationStubMaterial());
        Assert.Throws<GenerationGraphException>(() => graph.Validate());
    }

    [Test]
    public void UnknownRequirementFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:unknown", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", new[] { "missing" }))
            .AddMaterial(new GenerationStubMaterial());
        Assert.Throws<GenerationGraphException>(() => graph.Validate());
    }

    [Test]
    public void SelfRequirementFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:self", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", new[] { "A" }))
            .AddMaterial(new GenerationStubMaterial());
        Assert.Throws<GenerationGraphException>(() => graph.Validate());
    }

    [Test]
    public void CycleFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:cycle", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", new[] { "B" }))
            .AddColumn(new GenerationStubColumn("B", new[] { "A" }))
            .AddMaterial(new GenerationStubMaterial());
        Assert.Throws<GenerationGraphException>(() => graph.Validate());
    }

    [Test]
    public void NegativeRadiusFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:radius", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddColumn(new GenerationStubColumn("A", null, -1))
            .AddMaterial(new GenerationStubMaterial());
        Assert.Throws<GenerationGraphException>(() => graph.Validate());
    }

    [Test]
    public void AddingStagesAfterCompileFails()
    {
        var graph = new GenerationGraph(new GeneratorKey("test:frozen", 1), 1, WorldLayout.Standard, new MaterialRegistry())
            .AddMaterial(new GenerationStubMaterial());
        graph.Compile();
        Assert.Throws<InvalidOperationException>(() => graph.AddColumn(new GenerationStubColumn("late", null)));
    }
}

public sealed class GenerationFeatureGridTests
{
    [Test]
    public void PlacementIsDeterministicPerSaltAndCell()
    {
        var a = new FeatureGrid(32, 99UL, 0.5);
        var b = new FeatureGrid(32, 99UL, 0.5);
        var c = new FeatureGrid(32, 100UL, 0.5);
        int matchingAB = 0;
        int differsAC = 0;
        for (int cx = -4; cx <= 4; cx++)
        {
            for (int cz = -4; cz <= 4; cz++)
            {
                bool hasA = a.TryGetFeature(cx, cz, out Feature fa);
                bool hasB = b.TryGetFeature(cx, cz, out Feature fb);
                bool hasC = c.TryGetFeature(cx, cz, out Feature fc);
                Assert.Equal(hasA, hasB);
                if (hasA)
                {
                    Assert.Equal(fa, fb);
                    matchingAB++;
                }
                if (hasA != hasC || (hasA && fa != fc))
                {
                    differsAC++;
                }
            }
        }
        Assert.True(matchingAB > 0);
        Assert.True(differsAC > 0);
    }

    [Test]
    public void FeatureStaysInsideItsCell()
    {
        var grid = new FeatureGrid(16, 7UL, 1.0);
        for (int cx = -3; cx <= 3; cx++)
        {
            for (int cz = -3; cz <= 3; cz++)
            {
                Assert.True(grid.TryGetFeature(cx, cz, out Feature f));
                Assert.Equal(cx, f.CellX);
                Assert.Equal(cz, f.CellZ);
                Assert.Equal(cx, grid.CellOf(f.X));
                Assert.Equal(cz, grid.CellOf(f.Z));
            }
        }
    }

    [Test]
    public void NeighbourEnumerationCrossesBordersOfCells()
    {
        var grid = new FeatureGrid(16, 3UL, 1.0);
        Span<Feature> buffer = stackalloc Feature[16];
        // Square [14,16] x [14,16] overlaps cells (0,0), (1,0), (0,1), (1,1).
        int count = grid.Collect(15, 15, 1, buffer);
        Assert.Equal(4, count);
    }

    [Test]
    public void NeighbourEnumerationHandlesNegativeCoordinates()
    {
        var grid = new FeatureGrid(16, 3UL, 1.0);
        Span<Feature> buffer = stackalloc Feature[16];
        // Square [-17,-15] x [-17,-15] overlaps cells (-2,-2), (-1,-2), (-2,-1), (-1,-1).
        int count = grid.Collect(-16, -16, 1, buffer);
        Assert.Equal(4, count);
        bool sawMinusOne = false;
        for (int i = 0; i < count; i++)
        {
            Assert.True(buffer[i].CellX == -1 || buffer[i].CellX == -2);
            Assert.True(buffer[i].CellZ == -1 || buffer[i].CellZ == -2);
            sawMinusOne |= buffer[i].CellX == -1 && buffer[i].CellZ == -1;
        }
        Assert.True(sawMinusOne);
        Assert.Equal(-1, grid.CellOf(-1));
    }

    [Test]
    public void ZeroProbabilityProducesNoFeatures()
    {
        var grid = new FeatureGrid(16, 3UL, 0.0);
        Assert.True(!grid.TryGetFeature(0, 0, out _));
    }

    [Test]
    public void TooSmallBufferThrows()
    {
        var grid = new FeatureGrid(16, 3UL, 1.0);
        Assert.Throws<ArgumentException>(() =>
        {
            Span<Feature> small = new Feature[1];
            grid.Collect(15, 15, 1, small);
        });
    }
}

public sealed class GenerationZoneMapTests
{
    [Test]
    public void BandsAndRectanglesRouteToTheirFields()
    {
        var fallback = new GenerationConstField("fallback", 1);
        var band = new GenerationConstField("band", 2);
        var rect = new GenerationConstField("rect", 3);
        var map = new ZoneMap(fallback,
            ZoneRect.Band(0, 10, band),
            new ZoneRect(-5, 5, 100, 200, rect));

        Assert.True(ReferenceEquals(map.Route(-1000, 5), band));
        Assert.True(ReferenceEquals(map.Route(3, 11), fallback));
        Assert.True(ReferenceEquals(map.Route(0, 150), rect));
        Assert.True(ReferenceEquals(map.Route(6, 150), fallback));

        var sample = new ColumnSample();
        map.SampleColumn(0, 150, ref sample);
        Assert.Equal((ushort)3, map.MaterialAt(0, 10, 150, in sample).Value);
        Assert.Equal((ushort)1, map.MaterialAt(50, 10, 50, in sample).Value);
    }

    [Test]
    public void FirstMatchingZoneWins()
    {
        var first = new GenerationConstField("first", 1);
        var second = new GenerationConstField("second", 2);
        var fallback = new GenerationConstField("fallback", 3);
        var map = new ZoneMap(fallback,
            new ZoneRect(0, 10, 0, 10, first),
            new ZoneRect(5, 15, 5, 15, second));
        Assert.True(ReferenceEquals(map.Route(7, 7), first));
        Assert.True(ReferenceEquals(map.Route(12, 12), second));
    }

    [Test]
    public void KeyContainsChildKeys()
    {
        var map = new ZoneMap(new GenerationConstField("fallback", 1), ZoneRect.Band(0, 1, new GenerationConstField("child", 2)));
        Assert.True(map.Key.Name.Contains("child", StringComparison.Ordinal));
        Assert.True(map.Key.Name.Contains("fallback", StringComparison.Ordinal));
    }

    [Test]
    public void NullOrEmptyZoneIsRejected()
    {
        var fallback = new GenerationConstField("fallback", 1);
        Assert.Throws<ArgumentException>(() => new ZoneMap(fallback, ZoneRect.Band(0, 1, null!)));
        Assert.Throws<ArgumentException>(() => new ZoneMap(fallback, new ZoneRect(5, 4, 0, 1, fallback)));
    }
}

public sealed class GenerationGoldenTests
{
    /// <summary>
    /// Hash of the 64x64 surface heights at the origin for seed 12345, generator "redstrata:hills" v1.
    /// Changing this value means the generator output changed: bump HillsGenerator.Version and record a new constant.
    /// </summary>
    internal const ulong GoldenSurfaceHash = 16002971728112366989UL;

    [Test]
    public void HillsSurfaceHashMatchesGolden()
    {
        var field = GenerationSupport.BuildHills(12345);
        int[] heights = GenerationSupport.SurfaceRaw(field, 0, 0, 64);
        ulong h = 0;
        foreach (int raw in heights)
        {
            h = Hash64.Mix(h, raw);
        }
        Assert.Equal(GoldenSurfaceHash, h);
    }
}
