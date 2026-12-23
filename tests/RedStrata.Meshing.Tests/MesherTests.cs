using System;
using System.Diagnostics;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Meshing.Tests;

/// <summary>Tests for <see cref="SectionMesher"/> and <see cref="MeshBuffer"/>.</summary>
public static class MesherTests
{
    private static readonly WorldLayout Layout = new WorldLayout(-64, 192);

    private static MeshBuffer Mesh(Func<int, int, int, ushort> material, int cx, int sy, int cz)
    {
        var mesher = new SectionMesher(new FakeWorld(material), Layout, FakeWorld.Resolve);
        var buffer = new MeshBuffer();
        mesher.Build(cx, sy, cz, buffer);
        return buffer;
    }

    private static Func<int, int, int, ushort> Solid(params (int x, int y, int z)[] cells)
    {
        return (x, y, z) =>
        {
            foreach (var c in cells)
            {
                if (c.x == x && c.y == y && c.z == z) return 1;
            }
            return 0;
        };
    }

    /// <summary>Reads vertex i of the opaque list: x, y, z, flags(normal|ao<<3|cutout 0x20|turned 0x40|emissive 0x80), layer lo, layer hi, light, tint.</summary>
    private static byte[] Vertex(MeshBuffer m, int i, bool translucent = false)
    {
        var span = translucent ? m.Translucent : m.Opaque;
        var v = new byte[8];
        span.Slice(i * 8, 8).CopyTo(v);
        return v;
    }

    private static int CountNormal(MeshBuffer m, byte normal)
    {
        int count = 0;
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            if ((Vertex(m, i)[3] & 7) == normal) count++;
        }
        return count;
    }

    [Test]
    public static void SingleCubeMakesSixQuads()
    {
        // Cube at local (5,5,5) in section (0,0,0), world y 0..15 for sy=0.
        var m = Mesh(Solid((5, 5, 5)), 0, 0, 0);
        Assert.Equal(24, m.OpaqueVertexCount);
        Assert.Equal(0, m.TranslucentVertexCount);
        for (byte n = 0; n < 6; n++)
        {
            Assert.Equal(4, CountNormal(m, n));
        }
    }

    [Test]
    public static void SingleCubeQuadsAreCounterClockwiseFromNormal()
    {
        var m = Mesh(Solid((5, 5, 5)), 0, 0, 0);
        // Check that the +X face (normal 0) lies at x = 6 and its quad winds CCW about +X.
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            var v = Vertex(m, i);
            if ((v[3] & 7) == 0) Assert.Equal(6, v[0]);
            if ((v[3] & 7) == 1) Assert.Equal(5, v[0]);
        }
    }

    [Test]
    public static void AdjacentCubesCullSharedFaces()
    {
        var m = Mesh(Solid((5, 5, 5), (6, 5, 5)), 0, 0, 0);
        // Two cubes merged into a 2x1x1 box: 6 faces, 24 vertices.
        Assert.Equal(24, m.OpaqueVertexCount);
        Assert.Equal(4, CountNormal(m, 0));
        Assert.Equal(4, CountNormal(m, 1));
    }

    [Test]
    public static void FloorMergesIntoOneTopQuad()
    {
        // 16x16 floor at y=0 of section sy=0.
        var m = Mesh((x, y, z) => y == 0 ? (ushort)1 : (ushort)0, 0, 0, 0);
        // Infinite floor in the fake world: only the top (+Y) and bottom (-Y) faces exist, each merged to one quad.
        Assert.Equal(4, CountNormal(m, 2));
        Assert.Equal(4, CountNormal(m, 3));
        Assert.Equal(8, m.OpaqueVertexCount);
    }

    [Test]
    public static void InsideCornerAmbientOcclusionDarkens()
    {
        // Floor at y=0 with a cube at (5,1,5); the top of the floor next to the cube's base is occluded.
        var m = Mesh(Floor16Plus((5, 1, 5)), 0, 0, 0);
        bool sawOccluded = false;
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            var v = Vertex(m, i);
            if ((v[3] & 7) == 2 && ((v[3] >> 3) & 3) < 3) sawOccluded = true;
        }
        Assert.True(sawOccluded, "expected an occluded AO vertex on the floor next to the cube");
    }

    private static Func<int, int, int, ushort> Floor16Plus((int x, int y, int z) cube) =>
        (x, y, z) => (y == 0 || (x == cube.x && y == cube.y && z == cube.z)) ? (ushort)1 : (ushort)0;

    [Test]
    public static void TurnedBitTellsTheCornerOfAVertex()
    {
        // Scattered cubes give faces of all directions with uneven occlusion.
        MeshBuffer m = Mesh((x, y, z) => (((x * 7) + (y * 11) + (z * 13) + (x * y * z)) % 5) < 2 ? (ushort)1 : (ushort)0, 0, 0, 0);
        int[] turned = new int[6], straight = new int[6];
        for (int q = 0; q < m.OpaqueVertexCount; q += 4)
        {
            int normal = Vertex(m, q)[3] & 7, u = ((normal / 2) + 1) % 3, v = ((normal / 2) + 2) % 3;
            bool isTurned = (Vertex(m, q)[3] & 64) != 0;
            (isTurned ? turned : straight)[normal]++;
            int[] us = Enumerable.Range(0, 4).Select(i => (int)Vertex(m, q + i)[u]).ToArray(), vs = Enumerable.Range(0, 4).Select(i => (int)Vertex(m, q + i)[v]).ToArray();
            for (int i = 0; i < 4; i++)
            {
                // The same as in the vertex shader.
                int k = (i + (isTurned ? 1 : 0)) & 3;
                (bool a, bool b) = (((k + 1) & 2) != 0, (k & 2) != 0);
                (a, b) = (normal & 1) == 0 ? (a, b) : (b, a);
                Assert.Equal(isTurned, (Vertex(m, q + i)[3] & 64) != 0);
                Assert.Equal((a ? us.Max() : us.Min(), b ? vs.Max() : vs.Min()), (us[i], vs[i]));
            }
        }

        Assert.True(turned.All(n => n > 0) && straight.All(n => n > 0), $"{string.Join(" ", turned)}, {string.Join(" ", straight)}");
    }

    [Test]
    public static void TranslucentNextToOpaqueIsSeparate()
    {
        var m = Mesh((x, y, z) =>
        {
            if (x == 5 && y == 5 && z == 5) return (ushort)1;
            if (x == 6 && y == 5 && z == 5) return (ushort)2;
            return (ushort)0;
        }, 0, 0, 0);
        Assert.Equal(24, m.OpaqueVertexCount);
        Assert.Equal(20, m.TranslucentVertexCount);
    }

    [Test]
    public static void EmissiveSetsBitSevenAndFullAo()
    {
        var m = Mesh((x, y, z) => (x == 5 && y == 5 && z == 5) ? (ushort)3 : (ushort)0, 0, 0, 0);
        Assert.Equal(24, m.OpaqueVertexCount);
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            byte flags = Vertex(m, i)[3];
            Assert.True((flags & 0x80) != 0, "emissive bit must be set");
            Assert.Equal(3, (flags >> 3) & 3);
        }
    }

    [Test]
    public static void EmptySectionGivesNoVertices()
    {
        var m = Mesh((x, y, z) => 0, 0, 0, 0);
        Assert.Equal(0, m.OpaqueVertexCount);
        Assert.Equal(0, m.TranslucentVertexCount);
    }

    [Test]
    public static void OutOfRangeSectionGivesNoVertices()
    {
        var m = Mesh((x, y, z) => 1, 0, 1000, 0);
        Assert.Equal(0, m.OpaqueVertexCount);
        Assert.Equal(0, m.TranslucentVertexCount);
    }

    [Test]
    public static void SecondBuildResetsCounts()
    {
        var mesher = new SectionMesher(new FakeWorld(Solid((5, 5, 5))), Layout, FakeWorld.Resolve);
        var buffer = new MeshBuffer();
        mesher.Build(0, 0, 0, buffer);
        Assert.Equal(24, buffer.OpaqueVertexCount);
        mesher.Build(0, 0, 0, buffer);
        Assert.Equal(24, buffer.OpaqueVertexCount);
    }

    [Test]
    public static void TimingLogsPerSection()
    {
        var mesher = new SectionMesher(new FakeWorld(Floor16Plus((5, 1, 5))), Layout, FakeWorld.Resolve);
        var buffer = new MeshBuffer();
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) mesher.Build(0, 0, 0, buffer);
        sw.Stop();
        Console.WriteLine($"[timing] SectionMesher.Build: {sw.Elapsed.TotalMilliseconds / 10:F3} ms per section");
    }
}
