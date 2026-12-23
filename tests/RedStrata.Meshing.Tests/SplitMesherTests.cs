using System;
using System.Diagnostics;
using System.Threading;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Meshing.Tests;

/// <summary>Tests for the Gather / BuildFromInput split of <see cref="SectionMesher"/>.</summary>
public static class SplitMesherTests
{
    private static readonly WorldLayout Layout = new WorldLayout(-64, 192);

    /// <summary>Mixed terrain: solid below a wavy surface, plus translucent, emissive, cutout and cross cells.</summary>
    private static ushort Terrain(int x, int y, int z)
    {
        int h = 4 + ((x * 7 + z * 13) & 7);
        if (y < h) return (ushort)((x + z) % 11 == 0 ? 3 : 1);
        if (y == h && (x + z) % 5 == 0) return 7;
        if (y == h && (x + z) % 7 == 0) return 6;
        if (y <= 6 && y >= h) return 2;
        return 0;
    }

    private static byte[] Bytes(MeshBuffer b)
    {
        var all = new byte[b.Opaque.Length + b.Translucent.Length];
        b.Opaque.CopyTo(all);
        b.Translucent.CopyTo(all.AsSpan(b.Opaque.Length));
        return all;
    }

    private static readonly (int cx, int sy, int cz)[] Sections =
    {
        (0, 0, 0), (-1, 0, -1), (3, -2, 5), (2, 1, -4), (0, 200, 0),
    };

    [Test]
    public static void BuildFromInputMatchesBuild()
    {
        var mesher = new SectionMesher(new FakeWorld(Terrain), Layout, FakeWorld.Resolve);
        var input = new SectionInput();
        foreach (var (cx, sy, cz) in Sections)
        {
            var a = new MeshBuffer();
            var b = new MeshBuffer();
            mesher.Build(cx, sy, cz, a);
            mesher.Gather(cx, sy, cz, input);
            mesher.BuildFromInput(input, b);
            Assert.SequenceEqual(Bytes(a), Bytes(b));
        }
    }

    [Test]
    public static void LayoutOnlyWorkerProducesSameBytes()
    {
        var owner = new SectionMesher(new FakeWorld(Terrain), Layout, FakeWorld.Resolve);
        var worker = new SectionMesher(Layout);
        var input = new SectionInput();
        foreach (var (cx, sy, cz) in Sections)
        {
            var a = new MeshBuffer();
            var b = new MeshBuffer();
            owner.Build(cx, sy, cz, a);
            owner.Gather(cx, sy, cz, input);
            worker.BuildFromInput(input, b);
            Assert.SequenceEqual(Bytes(a), Bytes(b));
        }
    }

    [Test]
    public static void GatherOnLayoutOnlyMesherThrows()
    {
        var worker = new SectionMesher(Layout);
        Assert.Throws<InvalidOperationException>(() => worker.Gather(0, 0, 0, new SectionInput()));
        Assert.Throws<InvalidOperationException>(() => worker.Build(0, 0, 0, new MeshBuffer()));
    }

    [Test]
    public static void OutOfRangeSectionAndResetGiveEmptyMesh()
    {
        var mesher = new SectionMesher(new FakeWorld(Terrain), Layout, FakeWorld.Resolve);
        var input = new SectionInput();
        var output = new MeshBuffer();
        mesher.Gather(0, 0, 0, input);
        mesher.BuildFromInput(input, output);
        Assert.True(output.OpaqueVertexCount > 0);
        input.Version = 5;
        input.Reset();
        Assert.Equal(0, input.Version);
        mesher.BuildFromInput(input, output);
        Assert.Equal(0, output.OpaqueVertexCount);
        mesher.Gather(0, 200, 0, input);
        Assert.False(input.HasData);
    }

    [Test]
    public static void ParallelBuildMatchesSequential()
    {
        var owner = new SectionMesher(new FakeWorld(Terrain), Layout, FakeWorld.Resolve);
        const int count = 16;
        var inputs = new SectionInput[count];
        var expected = new byte[count][];
        var tmp = new MeshBuffer();
        for (int i = 0; i < count; i++)
        {
            inputs[i] = new SectionInput();
            owner.Gather(i - 8, i % 3 - 1, i * 3 - 20, inputs[i]);
            owner.BuildFromInput(inputs[i], tmp);
            expected[i] = Bytes(tmp);
        }

        var actual = new byte[count][];
        var threads = new Thread[4];
        for (int t = 0; t < threads.Length; t++)
        {
            int offset = t;
            threads[t] = new Thread(() =>
            {
                var mesher = new SectionMesher(Layout);
                var buffer = new MeshBuffer();
                for (int i = offset; i < count; i += threads.Length)
                {
                    mesher.BuildFromInput(inputs[i], buffer);
                    actual[i] = Bytes(buffer);
                }
            });
            threads[t].Start();
        }

        foreach (var thread in threads) thread.Join();
        for (int i = 0; i < count; i++)
        {
            Assert.SequenceEqual(expected[i], actual[i]);
        }
    }

    [Test]
    public static void GatherVersusBuildTiming()
    {
        var mesher = new SectionMesher(new FakeWorld(Terrain), Layout, FakeWorld.Resolve);
        var input = new SectionInput();
        var output = new MeshBuffer();
        const int iterations = 200;
        mesher.Gather(0, 0, 0, input);
        mesher.BuildFromInput(input, output);
        long g0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) mesher.Gather(0, 0, 0, input);
        long g1 = Stopwatch.GetTimestamp();
        for (int i = 0; i < iterations; i++) mesher.BuildFromInput(input, output);
        long g2 = Stopwatch.GetTimestamp();
        double toUs = 1e6 / Stopwatch.Frequency / iterations;
        Console.WriteLine($"  timing: Gather {(g1 - g0) * toUs:F1} us, BuildFromInput {(g2 - g1) * toUs:F1} us per section");
    }
}
