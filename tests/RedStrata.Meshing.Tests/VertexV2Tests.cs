using System;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing.Tests;

public static class VertexV2Tests
{
    private static readonly WorldLayout Layout = new(0, 64);

    private sealed class FuncLight : IVoxelLightQuery
    {
        private readonly Func<Int3, byte> _f;
        public FuncLight(Func<Int3, byte> f) => _f = f;
        public byte LightAt(Int3 cell) => _f(cell);
    }

    private static MeshBuffer Mesh(Func<int, int, int, ushort> material, IVoxelLightQuery? light = null)
    {
        var mesher = new SectionMesher(new FakeWorld(material), Layout, FakeWorld.Resolve, light);
        var buffer = new MeshBuffer();
        mesher.Build(0, 0, 0, buffer);
        return buffer;
    }

    private static ushort Cube(int x, int y, int z, ushort mat) => x == 5 && y == 5 && z == 5 ? mat : (ushort)0;

    private static byte[] Vertex(ReadOnlySpan<byte> list, int i) => list.Slice(i * 8, 8).ToArray();

    [Test]
    public static void LayerPerFace()
    {
        var m = Mesh((x, y, z) => Cube(x, y, z, 1));
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            byte[] v = Vertex(m.Opaque, i);
            int normal = v[3] & 7;
            int layer = v[4] | (v[5] << 8);
            Assert.Equal(normal == 2 ? 1 : normal == 3 ? 3 : 2, layer);
        }
    }

    [Test]
    public static void LightPackedFromQuery()
    {
        var m = Mesh((x, y, z) => Cube(x, y, z, 1), new FuncLight(_ => 0xA7));
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            Assert.Equal(0xA7, (int)Vertex(m.Opaque, i)[6]);
        }
    }

    [Test]
    public static void NullLightIsFullSky()
    {
        var m = Mesh((x, y, z) => Cube(x, y, z, 1));
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            Assert.Equal(0x0F, (int)Vertex(m.Opaque, i)[6]);
        }
    }

    [Test]
    public static void CornerLightAveragesOpenCells()
    {
        // Light 15 sky at y >= 6 and 0 below: the +Y face of the cube sits in the open, so uniform 15.
        var m = Mesh((x, y, z) => Cube(x, y, z, 1), new FuncLight(c => (byte)(c.Y >= 6 ? 0x0F : 0x00)));
        for (int i = 0; i < m.OpaqueVertexCount; i++)
        {
            byte[] v = Vertex(m.Opaque, i);
            if ((v[3] & 7) == 2) Assert.Equal(0x0F, (int)v[6]);
        }
    }

    [Test]
    public static void CutoutAndCrossSetCutoutBit()
    {
        var m = Mesh((x, y, z) => Cube(x, y, z, 6));
        Assert.Equal(24, m.OpaqueVertexCount);
        for (int i = 0; i < 24; i++) Assert.True((Vertex(m.Opaque, i)[3] & 0x20) != 0);
        var c = Mesh((x, y, z) => Cube(x, y, z, 1));
        Assert.True((Vertex(c.Opaque, 0)[3] & 0x20) == 0);
    }

    [Test]
    public static void CrossEmitsFourQuads()
    {
        var m = Mesh((x, y, z) => Cube(x, y, z, 7), new FuncLight(_ => 0x5C));
        Assert.Equal(16, m.OpaqueVertexCount);
        int n6 = 0, n7 = 0;
        for (int i = 0; i < 16; i++)
        {
            byte[] v = Vertex(m.Opaque, i);
            if ((v[3] & 7) == 6) n6++;
            if ((v[3] & 7) == 7) n7++;
            Assert.True((v[3] & 0x20) != 0);
            Assert.Equal(3, (v[3] >> 3) & 3);
            Assert.Equal(0x5C, (int)v[6]);
            Assert.Equal(9, v[4] | (v[5] << 8));
            Assert.Equal(3, (int)v[7]);
        }

        Assert.Equal(8, n6);
        Assert.Equal(8, n7);
    }

    [Test]
    public static void MergeBreaksWhenLightDiffers()
    {
        // 4x1 floor of material 1 at y=0; light differs between x<2 and x>=2.
        Func<int, int, int, ushort> floor = (x, y, z) => y == 0 && x < 4 && z == 0 ? (ushort)1 : (ushort)0;
        var merged = Mesh(floor, new FuncLight(_ => 0x0F));
        var split = Mesh(floor, new FuncLight(c => (byte)(c.X < 2 ? 0x05 : 0x0F)));
        int topMerged = TopQuads(merged);
        int topSplit = TopQuads(split);
        Assert.True(topSplit > topMerged, "differing light must prevent merging");
    }

    private static int TopQuads(MeshBuffer m)
    {
        int n = 0;
        for (int i = 0; i < m.OpaqueVertexCount; i++) if ((Vertex(m.Opaque, i)[3] & 7) == 2) n++;
        return n / 4;
    }

    [Test]
    public static void EmissiveBit()
    {
        var m = Mesh((x, y, z) => Cube(x, y, z, 3));
        for (int i = 0; i < m.OpaqueVertexCount; i++) Assert.True((Vertex(m.Opaque, i)[3] & 0x80) != 0);
    }
}
